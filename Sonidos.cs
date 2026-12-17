using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SonidosEntrada
{
    // ---------------------------------------------------------------- Log
    static class Log
    {
        static readonly bool activo = Environment.GetEnvironmentVariable("SONIDOS_DEBUG") == "1";
        static readonly object candado = new object();

        public static void Escribir(string mensaje)
        {
            if (!activo) return;
            try
            {
                lock (candado)
                {
                    string ruta = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debug.log");
                    File.AppendAllText(ruta, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + mensaje + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        // Los errores se guardan siempre, aunque SONIDOS_DEBUG no este activo.
        public static void Error(string mensaje)
        {
            try
            {
                lock (candado)
                {
                    string ruta = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log");
                    File.AppendAllText(ruta, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + mensaje + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------- Audio WAV (mezclador)
    class SonidoPcm
    {
        public short[] Muestras; // estereo entrelazado a 44100 Hz
        public int Frames;
    }

    static class LectorWav
    {
        public const int FRECUENCIA = 44100;
        public const double DURACION_MAXIMA = 30.0; // segundos; mas largo -> reproductor multimedia

        public static SonidoPcm Cargar(string ruta)
        {
            byte[] bytes = File.ReadAllBytes(ruta);
            if (bytes.Length < 44 ||
                Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
                throw new InvalidDataException("El archivo no es un WAV valido.");

            int formato = 0, canales = 0, bits = 0, frecuencia = 0;
            int inicioDatos = -1, largoDatos = 0;
            int pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                string id = Encoding.ASCII.GetString(bytes, pos, 4);
                uint tamU = BitConverter.ToUInt32(bytes, pos + 4);
                int inicio = pos + 8;
                if (id == "fmt ")
                {
                    if (tamU < 16 || inicio + 16 > bytes.Length)
                        throw new InvalidDataException("Cabecera WAV incompleta.");
                    formato = BitConverter.ToUInt16(bytes, inicio);
                    canales = BitConverter.ToUInt16(bytes, inicio + 2);
                    frecuencia = (int)BitConverter.ToUInt32(bytes, inicio + 4);
                    bits = BitConverter.ToUInt16(bytes, inicio + 14);
                    if (formato == 0xFFFE)
                    {
                        if (tamU < 40 || inicio + 26 > bytes.Length)
                            throw new InvalidDataException("Formato WAV extensible invalido.");
                        formato = BitConverter.ToUInt16(bytes, inicio + 24);
                    }
                }
                else if (id == "data")
                {
                    inicioDatos = inicio;
                    long restante = bytes.Length - inicio;
                    largoDatos = tamU == 0 || tamU > restante ? (int)restante : (int)tamU;
                    break;
                }
                long siguiente = (long)inicio + tamU + (tamU & 1);
                if (siguiente > int.MaxValue) break;
                pos = (int)siguiente;
            }

            if (inicioDatos < 0 || formato == 0)
                throw new InvalidDataException("El WAV no contiene datos de audio.");
            bool esPcm = formato == 1;
            bool esFloat = formato == 3;
            if (!esPcm && !esFloat)
                throw new NotSupportedException("WAV en un formato que no es PCM.");
            if (esFloat && bits != 32)
                throw new NotSupportedException("WAV de coma flotante no soportado.");
            if (esPcm && bits != 8 && bits != 16 && bits != 24 && bits != 32)
                throw new NotSupportedException("WAV de " + bits + " bits no soportado.");
            if (canales < 1) throw new InvalidDataException("El WAV no tiene canales.");
            if (frecuencia <= 0) throw new InvalidDataException("Frecuencia de muestreo invalida.");

            int bytesMuestra = bits / 8;
            int bytesFrame = bytesMuestra * canales;
            int frames = largoDatos / bytesFrame;
            if (frames <= 0) throw new InvalidDataException("El WAV esta vacio.");
            double duracion = (double)frames / frecuencia;
            if (duracion > DURACION_MAXIMA)
                throw new NotSupportedException("WAV demasiado largo para el mezclador.");

            // Decodificar a float estereo (canales 1 y 2)
            float[] inter = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                int b = inicioDatos + f * bytesFrame;
                float izq = Decodificar(bytes, b, esFloat, bits);
                float der = canales > 1 ? Decodificar(bytes, b + bytesMuestra, esFloat, bits) : izq;
                inter[f * 2] = izq;
                inter[f * 2 + 1] = der;
            }

            // Remuestrear linealmente a 44100 Hz si hace falta
            float[] final = inter;
            int framesSalida = frames;
            if (frecuencia != FRECUENCIA)
            {
                framesSalida = (int)Math.Round((double)frames * FRECUENCIA / frecuencia);
                if (framesSalida < 1) framesSalida = 1;
                final = new float[framesSalida * 2];
                double paso = (double)frecuencia / FRECUENCIA;
                for (int i = 0; i < framesSalida; i++)
                {
                    double sp = i * paso;
                    int i0 = (int)sp;
                    if (i0 >= frames - 1)
                    {
                        i0 = frames - 1;
                        final[i * 2] = inter[i0 * 2];
                        final[i * 2 + 1] = inter[i0 * 2 + 1];
                        continue;
                    }
                    double frac = sp - i0;
                    final[i * 2] = (float)(inter[i0 * 2] * (1 - frac) + inter[(i0 + 1) * 2] * frac);
                    final[i * 2 + 1] = (float)(inter[i0 * 2 + 1] * (1 - frac) + inter[(i0 + 1) * 2 + 1] * frac);
                }
            }

            short[] muestras = new short[framesSalida * 2];
            for (int i = 0; i < muestras.Length; i++)
            {
                float v = final[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                muestras[i] = (short)Math.Round(v * 32767f);
            }
            SonidoPcm s = new SonidoPcm();
            s.Muestras = muestras;
            s.Frames = framesSalida;
            return s;
        }

        static float Decodificar(byte[] b, int o, bool esFloat, int bits)
        {
            if (esFloat)
            {
                float v = BitConverter.ToSingle(b, o);
                return float.IsNaN(v) ? 0f : v;
            }
            if (bits == 8) return (b[o] - 128) / 128f;
            if (bits == 16) return BitConverter.ToInt16(b, o) / 32768f;
            if (bits == 24)
            {
                int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
                if ((v & 0x800000) != 0) v |= ~0xFFFFFF;
                return v / 8388608f;
            }
            return BitConverter.ToInt32(b, o) / 2147483648f;
        }
    }

    // Decodifica formatos comprimidos a PCM con Media Foundation, para que el
    // mezclador pueda aplicar el mismo volumen y el mismo solapamiento que al WAV.
    static class LectorMedia
    {
        public const double DURACION_MAXIMA = 60.0;

        const int MF_VERSION = 0x00020070;
        const int MFSTARTUP_FULL = 0;
        const int MF_SOURCE_READER_FIRST_AUDIO_STREAM = unchecked((int)0xFFFFFFFD);
        const int MF_SOURCE_READER_ALL_STREAMS = unchecked((int)0xFFFFFFFE);
        const int MF_SOURCE_READERF_ERROR = 0x1;
        const int MF_SOURCE_READERF_ENDOFSTREAM = 0x2;

        static bool iniciado;
        static bool disponible;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(int dwStreamIndex, out int pfSelected);
            [PreserveSig] int SetStreamSelection(int dwStreamIndex, int fSelected);
            [PreserveSig] int GetNativeMediaType(int dwStreamIndex, int dwMediaTypeIndex, out IntPtr ppMediaType);
            [PreserveSig] int GetCurrentMediaType(int dwStreamIndex, out IntPtr ppMediaType);
            [PreserveSig] int SetCurrentMediaType(int dwStreamIndex, IntPtr pdwReserved, IntPtr pMediaType);
            [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, IntPtr varPosition);
            [PreserveSig] int ReadSample(int dwStreamIndex, int dwControlFlags, out int pdwActualStreamIndex,
                out int pdwStreamFlags, out long pllTimestamp, out IMFSample ppSample);
            [PreserveSig] int Flush(int dwStreamIndex);
            [PreserveSig] int GetServiceForStream(int dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
            [PreserveSig] int GetPresentationAttribute(int dwStreamIndex, ref Guid guidAttribute, IntPtr pvarAttribute);
        }

        [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out int pcbMaxLength, out int pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out int pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(int cbCurrentLength);
            [PreserveSig] int GetMaxLength(out int pcbMaxLength);
        }

        [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSample
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, out int pbResult);
            [PreserveSig] int Compare(IntPtr pTheirs, int matchType, out int pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out int punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out long punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out int pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, int cchBufSize, out int pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out int pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out int pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, int cbBufSize, out int pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out int pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, int unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, long unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, int cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, IntPtr pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out int pcItems);
            [PreserveSig] int GetItemByIndex(int unIndex, out Guid pGuidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IntPtr pDest);
            [PreserveSig] int GetSampleFlags(out int pdwSampleFlags);
            [PreserveSig] int SetSampleFlags(int dwSampleFlags);
            [PreserveSig] int GetSampleTime(out long phnsSampleTime);
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            [PreserveSig] int GetBufferCount(out int pdwBufferCount);
            [PreserveSig] int GetBufferByIndex(int dwIndex, out IntPtr ppBuffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            [PreserveSig] int AddBuffer(IntPtr pBuffer);
            [PreserveSig] int RemoveBufferByIndex(int dwIndex);
            [PreserveSig] int RemoveAllBuffers();
            [PreserveSig] int GetTotalLength(out int pcbTotalLength);
            [PreserveSig] int CopyToBuffer(IntPtr pBuffer);
        }

        [DllImport("mfplat.dll")]
        static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")]
        static extern int MFShutdown();
        [DllImport("mfplat.dll")]
        static extern int MFCreateMediaType(out IntPtr ppMFType);
        [DllImport("mfplat.dll")]
        static extern int MFInitMediaTypeFromWaveFormatEx(IntPtr pMFType, ref WAVEFORMATEX pWaveFormat, int cbBufSize);
        [DllImport("mfplat.dll")]
        static extern int MFCreateWaveFormatExFromMFMediaType(IntPtr pMFType, out IntPtr ppWF, out int pcbSize, int flags);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IMFSourceReader reader);
        [DllImport("ole32.dll")]
        static extern void CoTaskMemFree(IntPtr p);

        public static void Iniciar()
        {
            if (iniciado) return;
            iniciado = true;
            try
            {
                int hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
                disponible = hr >= 0;
                if (!disponible) Log.Escribir("Media Foundation no disponible: 0x" + hr.ToString("X8"));
                else Log.Escribir("Media Foundation iniciado");
            }
            catch (Exception ex)
            {
                disponible = false;
                Log.Escribir("No se pudo iniciar Media Foundation: " + ex.Message);
            }
        }

        public static void Cerrar()
        {
            if (!iniciado) return;
            try
            {
                if (disponible) MFShutdown();
            }
            catch { }
            disponible = false;
            iniciado = false;
        }

        public static SonidoPcm Cargar(string ruta)
        {
            Iniciar();
            if (!disponible)
                throw new NotSupportedException("Media Foundation no esta disponible.");

            IMFSourceReader reader = null;
            try
            {
                string url = new Uri(Path.GetFullPath(ruta)).AbsoluteUri;
                int hr = MFCreateSourceReaderFromURL(url, IntPtr.Zero, out reader);
                if (hr < 0)
                    throw new NotSupportedException("No se pudo abrir el audio (0x" + hr.ToString("X8") + ").");

                reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, 0);
                reader.SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 1);

                IntPtr nativePtr = IntPtr.Zero;
                int canales = 2;
                int frecuencia = 44100;
                try
                {
                    hr = reader.GetNativeMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out nativePtr);
                    if (hr < 0)
                        throw new NotSupportedException("El archivo no contiene audio (0x" + hr.ToString("X8") + ").");
                    IntPtr wfPtr = IntPtr.Zero;
                    int wfSize = 0;
                    try
                    {
                        hr = MFCreateWaveFormatExFromMFMediaType(nativePtr, out wfPtr, out wfSize, 0);
                        if (hr < 0 || wfPtr == IntPtr.Zero)
                            throw new NotSupportedException("No se pudo leer el formato de audio (0x" + hr.ToString("X8") + ").");
                        WAVEFORMATEX nativo = (WAVEFORMATEX)Marshal.PtrToStructure(wfPtr, typeof(WAVEFORMATEX));
                        if (nativo.nChannels > 0) canales = nativo.nChannels;
                        if (nativo.nSamplesPerSec > 0) frecuencia = (int)nativo.nSamplesPerSec;
                    }
                    finally
                    {
                        if (wfPtr != IntPtr.Zero) CoTaskMemFree(wfPtr);
                    }
                }
                finally
                {
                    if (nativePtr != IntPtr.Zero) Marshal.Release(nativePtr);
                }

                if (canales > 8) canales = 8;
                WAVEFORMATEX salida = new WAVEFORMATEX();
                salida.wFormatTag = 1;
                salida.nChannels = (ushort)canales;
                salida.nSamplesPerSec = (uint)frecuencia;
                salida.wBitsPerSample = 16;
                salida.nBlockAlign = (ushort)(canales * 2);
                salida.nAvgBytesPerSec = (uint)(frecuencia * canales * 2);

                IntPtr tipoPtr = IntPtr.Zero;
                try
                {
                    hr = MFCreateMediaType(out tipoPtr);
                    if (hr < 0)
                        throw new NotSupportedException("No se pudo crear el formato de salida (0x" + hr.ToString("X8") + ").");
                    hr = MFInitMediaTypeFromWaveFormatEx(tipoPtr, ref salida, Marshal.SizeOf(typeof(WAVEFORMATEX)));
                    if (hr < 0)
                        throw new NotSupportedException("No se pudo preparar el formato de salida (0x" + hr.ToString("X8") + ").");
                    hr = reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, IntPtr.Zero, tipoPtr);
                    if (hr < 0)
                        throw new NotSupportedException("Formato de audio no compatible (0x" + hr.ToString("X8") + ").");
                }
                finally
                {
                    if (tipoPtr != IntPtr.Zero) Marshal.Release(tipoPtr);
                }

                int bytesFrame = canales * 2;
                long maxBytes = (long)(DURACION_MAXIMA * frecuencia * bytesFrame);
                MemoryStream datos = new MemoryStream();
                try
                {
                    while (true)
                    {
                        int actual, flags;
                        long marca;
                        IMFSample muestra;
                        hr = reader.ReadSample(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out actual, out flags, out marca, out muestra);
                        if (hr < 0)
                            throw new NotSupportedException("Error leyendo el audio (0x" + hr.ToString("X8") + ").");
                        if ((flags & MF_SOURCE_READERF_ERROR) != 0)
                            throw new NotSupportedException("Error en el flujo de audio.");
                        if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0) break;
                        if (muestra == null) continue;

                        IMFMediaBuffer buffer = null;
                        try
                        {
                            hr = muestra.ConvertToContiguousBuffer(out buffer);
                            if (hr < 0 || buffer == null)
                                throw new NotSupportedException("No se pudo leer el bloque de audio (0x" + hr.ToString("X8") + ").");
                            IntPtr p;
                            int maximo, actualBytes;
                            hr = buffer.Lock(out p, out maximo, out actualBytes);
                            if (hr < 0)
                                throw new NotSupportedException("No se pudo bloquear el audio (0x" + hr.ToString("X8") + ").");
                            try
                            {
                                if (actualBytes > 0)
                                {
                                    if (datos.Length + actualBytes > maxBytes)
                                        throw new NotSupportedException("Audio demasiado largo para el mezclador.");
                                    byte[] bloque = new byte[actualBytes];
                                    Marshal.Copy(p, bloque, 0, actualBytes);
                                    datos.Write(bloque, 0, bloque.Length);
                                }
                            }
                            finally
                            {
                                buffer.Unlock();
                            }
                        }
                        finally
                        {
                            if (buffer != null) Marshal.ReleaseComObject(buffer);
                            Marshal.ReleaseComObject(muestra);
                        }
                    }

                    if (datos.Length < bytesFrame)
                        throw new InvalidDataException("El audio esta vacio.");
                    return Convertir(datos.ToArray(), canales, frecuencia, ruta);
                }
                finally
                {
                    datos.Dispose();
                }
            }
            finally
            {
                if (reader != null) Marshal.ReleaseComObject(reader);
            }
        }

        static SonidoPcm Convertir(byte[] bytes, int canales, int frecuencia, string ruta)
        {
            int bytesFrame = canales * 2;
            int frames = bytes.Length / bytesFrame;
            if (frames <= 0) throw new InvalidDataException("El audio esta vacio.");

            float[] inter = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                int b = f * bytesFrame;
                float izq = BitConverter.ToInt16(bytes, b) / 32768f;
                float der = canales > 1 ? BitConverter.ToInt16(bytes, b + 2) / 32768f : izq;
                inter[f * 2] = izq;
                inter[f * 2 + 1] = der;
            }

            float[] final = inter;
            int framesSalida = frames;
            if (frecuencia != LectorWav.FRECUENCIA)
            {
                framesSalida = (int)Math.Round((double)frames * LectorWav.FRECUENCIA / frecuencia);
                if (framesSalida < 1) framesSalida = 1;
                final = new float[framesSalida * 2];
                double paso = (double)frecuencia / LectorWav.FRECUENCIA;
                for (int i = 0; i < framesSalida; i++)
                {
                    double sp = i * paso;
                    int i0 = (int)sp;
                    if (i0 >= frames - 1)
                    {
                        i0 = frames - 1;
                        final[i * 2] = inter[i0 * 2];
                        final[i * 2 + 1] = inter[i0 * 2 + 1];
                        continue;
                    }
                    double frac = sp - i0;
                    final[i * 2] = (float)(inter[i0 * 2] * (1 - frac) + inter[(i0 + 1) * 2] * frac);
                    final[i * 2 + 1] = (float)(inter[i0 * 2 + 1] * (1 - frac) + inter[(i0 + 1) * 2 + 1] * frac);
                }
            }

            short[] muestras = new short[framesSalida * 2];
            for (int i = 0; i < muestras.Length; i++)
            {
                float v = final[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                muestras[i] = (short)Math.Round(v * 32767f);
            }
            SonidoPcm s = new SonidoPcm();
            s.Muestras = muestras;
            s.Frames = framesSalida;
            Log.Escribir("audio decodificado -> " + Path.GetFileName(ruta));
            return s;
        }
    }

    // Mezclador polifonico con winmm waveOut: cada pulsacion crea una voz nueva
    // que suena completa aunque se solape con las anteriores.
    class MezcladorWav : IDisposable
    {
        const int FRECUENCIA = 44100;
        const int CANALES = 2;
        const int FRAMES_BUFFER = 512;
        const int NUM_BUFFERS = 4;
        const int MAX_VOCES = 32;

        const uint WAVE_MAPPER = 0xFFFFFFFF;
        const uint CALLBACK_EVENT = 0x00050000;
        const uint WHDR_DONE = 0x00000001;
        const uint WHDR_PREPARED = 0x00000002;
        const uint WHDR_INQUEUE = 0x00000010;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr hwo, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();

        class Voz
        {
            public SonidoPcm Sonido;
            public int Pos;
        }

        readonly object candado = new object();
        readonly List<Voz> voces = new List<Voz>();
        readonly short[] mezcla = new short[FRAMES_BUFFER * CANALES];

        IntPtr hWaveOut = IntPtr.Zero;
        System.Threading.Thread hilo;
        System.Threading.AutoResetEvent evento;
        byte[][] buffers;
        GCHandle[] buffersPin;
        IntPtr[] headers;
        volatile bool corriendo;
        volatile int volumen = 100; // 0-200 %; se aplica al mezclar

        public bool Disponible { get; private set; }
        public string MotivoNoDisponible { get; private set; }

        public int Volumen
        {
            get { return volumen; }
            set
            {
                int v = value;
                if (v < 0) v = 0;
                if (v > 200) v = 200;
                volumen = v;
            }
        }

        public MezcladorWav()
        {
            try
            {
                Iniciar();
                Disponible = true;
            }
            catch (Exception ex)
            {
                MotivoNoDisponible = ex.Message;
                Disponible = false;
                Log.Escribir("Mezclador WAV no disponible: " + ex.Message);
                Limpiar();
            }
        }

        void Iniciar()
        {
            if (waveOutGetNumDevs() == 0) throw new Exception("No hay dispositivos de audio.");
            WAVEFORMATEX fmt = new WAVEFORMATEX();
            fmt.wFormatTag = 1;
            fmt.nChannels = CANALES;
            fmt.nSamplesPerSec = FRECUENCIA;
            fmt.wBitsPerSample = 16;
            fmt.nBlockAlign = (ushort)(CANALES * 2);
            fmt.nAvgBytesPerSec = (uint)(FRECUENCIA * fmt.nBlockAlign);
            fmt.cbSize = 0;

            evento = new System.Threading.AutoResetEvent(false);
            int r = waveOutOpen(out hWaveOut, WAVE_MAPPER, ref fmt, evento.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (r != 0)
            {
                hWaveOut = IntPtr.Zero;
                throw new Exception("waveOutOpen devolvio " + r);
            }

            int tamHdr = Marshal.SizeOf(typeof(WAVEHDR));
            int bytesBuffer = FRAMES_BUFFER * CANALES * 2;
            buffers = new byte[NUM_BUFFERS][];
            buffersPin = new GCHandle[NUM_BUFFERS];
            headers = new IntPtr[NUM_BUFFERS];
            for (int i = 0; i < NUM_BUFFERS; i++)
            {
                buffers[i] = new byte[bytesBuffer];
                buffersPin[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                headers[i] = Marshal.AllocHGlobal(tamHdr);
                WAVEHDR h = new WAVEHDR();
                h.lpData = buffersPin[i].AddrOfPinnedObject();
                h.dwBufferLength = (uint)bytesBuffer;
                Marshal.StructureToPtr(h, headers[i], false);
                int pr = waveOutPrepareHeader(hWaveOut, headers[i], (uint)tamHdr);
                if (pr != 0) throw new Exception("waveOutPrepareHeader devolvio " + pr);
            }

            corriendo = true;
            hilo = new System.Threading.Thread(BucleAudio);
            hilo.IsBackground = true;
            hilo.Name = "MezcladorWav";
            try { hilo.Priority = System.Threading.ThreadPriority.AboveNormal; } catch { }
            hilo.Start();
            Log.Escribir("Mezclador WAV iniciado (waveOut OK)");
        }

        void BucleAudio()
        {
            int tamHdr = Marshal.SizeOf(typeof(WAVEHDR));
            try
            {
                for (int i = 0; i < NUM_BUFFERS; i++)
                {
                    if (!corriendo) break;
                    EscribirBuffer(i, tamHdr);
                }
                while (corriendo)
                {
                    evento.WaitOne(50);
                    if (!corriendo) break;
                    for (int i = 0; i < NUM_BUFFERS; i++)
                    {
                        if (!corriendo) break;
                        WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[i], typeof(WAVEHDR));
                        if ((h.dwFlags & WHDR_INQUEUE) == 0)
                            EscribirBuffer(i, tamHdr);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Escribir("Error en bucle de audio: " + ex.Message);
            }
        }

        void EscribirBuffer(int i, int tamHdr)
        {
            Mezclar();
            Buffer.BlockCopy(mezcla, 0, buffers[i], 0, buffers[i].Length);
            WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[i], typeof(WAVEHDR));
            h.dwFlags &= ~WHDR_DONE;
            h.dwFlags |= WHDR_PREPARED;
            Marshal.StructureToPtr(h, headers[i], false);
            int r = waveOutWrite(hWaveOut, headers[i], (uint)tamHdr);
            if (r != 0) Log.Escribir("waveOutWrite devolvio " + r);
        }

        void Mezclar()
        {
            Array.Clear(mezcla, 0, mezcla.Length);
            lock (candado)
            {
                for (int v = voces.Count - 1; v >= 0; v--)
                {
                    Voz voz = voces[v];
                    short[] datos = voz.Sonido.Muestras;
                    int restante = datos.Length - voz.Pos;
                    int n = restante < mezcla.Length ? restante : mezcla.Length;
                    for (int i = 0; i < n; i++)
                    {
                        int suma = mezcla[i] + datos[voz.Pos + i];
                        if (suma > 32767) suma = 32767;
                        else if (suma < -32768) suma = -32768;
                        mezcla[i] = (short)suma;
                    }
                    voz.Pos += n;
                    if (voz.Pos >= datos.Length)
                    {
                        voces.RemoveAt(v);
                        Log.Escribir("mixer fin voz");
                    }
                }
            }

            // Ganancia global. Por encima del 100 % se recorta para no desbordar
            // el formato de 16 bits; el resultado suena mas fuerte sin distorsion
            // en los picos moderados.
            int ganancia = volumen;
            if (ganancia != 100)
            {
                for (int i = 0; i < mezcla.Length; i++)
                {
                    int v = mezcla[i] * ganancia / 100;
                    if (v > 32767) v = 32767;
                    else if (v < -32768) v = -32768;
                    mezcla[i] = (short)v;
                }
            }
        }

        public void Reproducir(SonidoPcm sonido)
        {
            if (!Disponible || sonido == null) return;
            lock (candado)
            {
                if (voces.Count >= MAX_VOCES) voces.RemoveAt(0);
                Voz v = new Voz();
                v.Sonido = sonido;
                v.Pos = 0;
                voces.Add(v);
                Log.Escribir("mixer inicio voz (activas=" + voces.Count + ")");
            }
        }

        public void DetenerVoces()
        {
            lock (candado) voces.Clear();
        }

        public void Cerrar()
        {
            corriendo = false;
            System.Threading.AutoResetEvent ev = evento;
            if (ev != null) { try { ev.Set(); } catch { } }
            System.Threading.Thread t = hilo;
            hilo = null;
            if (t != null) { try { t.Join(600); } catch { } }
            Limpiar();
            Disponible = false;
        }

        void Limpiar()
        {
            IntPtr h = hWaveOut;
            if (h != IntPtr.Zero)
            {
                try { waveOutReset(h); } catch { }
                if (headers != null)
                {
                    int tamHdr = Marshal.SizeOf(typeof(WAVEHDR));
                    for (int i = 0; i < headers.Length; i++)
                        if (headers[i] != IntPtr.Zero)
                            try { waveOutUnprepareHeader(h, headers[i], (uint)tamHdr); } catch { }
                }
            }
            if (headers != null)
            {
                for (int i = 0; i < headers.Length; i++)
                    if (headers[i] != IntPtr.Zero) { Marshal.FreeHGlobal(headers[i]); headers[i] = IntPtr.Zero; }
                headers = null;
            }
            if (h != IntPtr.Zero)
            {
                try { waveOutClose(h); } catch { }
                hWaveOut = IntPtr.Zero;
            }
            if (buffersPin != null)
            {
                for (int i = 0; i < buffersPin.Length; i++)
                    if (buffersPin[i].IsAllocated) buffersPin[i].Free();
                buffersPin = null;
            }
            if (evento != null) { try { evento.Close(); } catch { } evento = null; }
            buffers = null;
        }

        public void Dispose()
        {
            Cerrar();
        }
    }

    // -------------------------------------------------------- Motor de audio
    static class AudioEngine
    {
        public static Action<string> Error;

        const int VOCES_POR_MEDIA = 8;

        class VozMedia
        {
            public System.Windows.Media.MediaPlayer Player;
            public bool Ocupada;
            public long Turno;
        }

        class PoolMedia
        {
            public string Ruta;
            public readonly List<VozMedia> Voces = new List<VozMedia>();
            public long Contador;
        }

        static readonly MezcladorWav mezclador = new MezcladorWav();
        static readonly Dictionary<string, SonidoPcm> pcmCache =
            new Dictionary<string, SonidoPcm>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, PoolMedia> poolsMedia =
            new Dictionary<string, PoolMedia>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> sinMezclador =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static int volumen = 100;

        // Volumen global en porcentaje (0-200). El mezclador aplica la ganancia
        // directamente; MediaPlayer solo admite hasta 100 % y la recibe al
        // empezar cada reproduccion.
        public static int Volumen
        {
            get { return volumen; }
            set
            {
                if (value < 0) value = 0;
                if (value > 200) value = 200;
                volumen = value;
                mezclador.Volumen = value;
            }
        }

        // Los audios cortos van al mezclador: latencia baja y cada pulsacion suena
        // completa aunque se solape con otras. Los formatos comprimidos se decodifican
        // a PCM con Media Foundation para que el volumen tambien les afecte. Si algo
        // falla, se usa MediaPlayer en pool (su volumen maximo es 100 %).
        public static void Reproducir(string ruta)
        {
            if (mezclador.Disponible && !sinMezclador.Contains(ruta))
            {
                try
                {
                    SonidoPcm pcm;
                    if (!pcmCache.TryGetValue(ruta, out pcm))
                    {
                        string ext = Path.GetExtension(ruta).ToLowerInvariant();
                        pcm = ext == ".wav" ? LectorWav.Cargar(ruta) : LectorMedia.Cargar(ruta);
                        pcmCache[ruta] = pcm;
                    }
                    mezclador.Reproducir(pcm);
                    Log.Escribir("audio mixer -> " + Path.GetFileName(ruta));
                    return;
                }
                catch (Exception ex)
                {
                    sinMezclador.Add(ruta);
                    Log.Escribir("audio fuera del mezclador (" + ex.Message + "); se usa MediaPlayer");
                }
            }
            ReproducirMedia(ruta);
        }

        public static void ReproducirConWpf(string ruta)
        {
            ReproducirMedia(ruta);
        }

        static PoolMedia ObtenerPool(string ruta)
        {
            PoolMedia pool;
            if (poolsMedia.TryGetValue(ruta, out pool)) return pool;
            pool = new PoolMedia();
            pool.Ruta = ruta;
            poolsMedia[ruta] = pool;
            Log.Escribir("pool media creado -> " + Path.GetFileName(ruta));
            return pool;
        }

        static VozMedia CrearVozMedia(PoolMedia pool)
        {
            VozMedia v = new VozMedia();
            System.Windows.Media.MediaPlayer mp = new System.Windows.Media.MediaPlayer();
            v.Player = mp;
            mp.Volume = volumen >= 100 ? 1.0 : volumen / 100.0;
            mp.MediaFailed += delegate(object s, System.Windows.Media.ExceptionEventArgs e)
            {
                v.Ocupada = false;
                AlFallarMedia(s, e);
            };
            pool.Voces.Add(v);
            try { mp.Open(new Uri(pool.Ruta, UriKind.Absolute)); }
            catch (Exception ex) { Log.Escribir("Error abriendo media: " + ex.Message); }
            Log.Escribir("pool media voz creada (" + pool.Voces.Count + "/" + VOCES_POR_MEDIA + ")");
            return v;
        }

        static void ReproducirMedia(string ruta)
        {
            PoolMedia pool = ObtenerPool(ruta);
            VozMedia elegida = null;
            for (int i = 0; i < pool.Voces.Count; i++)
            {
                if (!pool.Voces[i].Ocupada) { elegida = pool.Voces[i]; break; }
            }
            if (elegida == null && pool.Voces.Count < VOCES_POR_MEDIA)
                elegida = CrearVozMedia(pool);
            if (elegida == null)
            {
                for (int i = 0; i < pool.Voces.Count; i++)
                    if (elegida == null || pool.Voces[i].Turno < elegida.Turno) elegida = pool.Voces[i];
            }
            if (elegida == null) throw new Exception("No se pudo crear el reproductor de audio.");

            long turno = ++pool.Contador;
            elegida.Turno = turno;
            elegida.Ocupada = true;
            elegida.Player.Volume = volumen >= 100 ? 1.0 : volumen / 100.0;
            System.EventHandler alTerminar = null;
            alTerminar = delegate(object s, EventArgs e)
            {
                elegida.Player.MediaEnded -= alTerminar;
                if (elegida.Turno == turno) elegida.Ocupada = false;
            };
            elegida.Player.MediaEnded += alTerminar;
            try
            {
                elegida.Player.Stop();
                elegida.Player.Position = TimeSpan.Zero;
            }
            catch (Exception ex)
            {
                Log.Escribir("aviso al reiniciar media: " + ex.Message);
            }
            elegida.Player.Play();
            Log.Escribir("audio media -> " + Path.GetFileName(ruta));
        }

        static void AlFallarMedia(object sender, System.Windows.Media.ExceptionEventArgs e)
        {
            string detalle = e.ErrorException != null ? e.ErrorException.Message : "formato no compatible";
            Log.Escribir("MediaFailed: " + detalle);
            if (Error != null) Error(detalle);
        }

        public static void Liberar(string ruta)
        {
            if (string.IsNullOrEmpty(ruta)) return;
            pcmCache.Remove(ruta);
            sinMezclador.Remove(ruta);
            PoolMedia pool;
            if (poolsMedia.TryGetValue(ruta, out pool))
            {
                poolsMedia.Remove(ruta);
                foreach (VozMedia v in pool.Voces)
                {
                    try { v.Player.Stop(); v.Player.Close(); } catch { }
                }
            }
        }

        public static void DetenerTodo()
        {
            mezclador.DetenerVoces();
            pcmCache.Clear();
            sinMezclador.Clear();
            foreach (string r in new List<string>(poolsMedia.Keys)) Liberar(r);
        }

        public static void Cerrar()
        {
            DetenerTodo();
            mezclador.Cerrar();
            LectorMedia.Cerrar();
        }
    }

    // ------------------------------------------------------------- Utilidades
    static class Dibujo
    {
        public static GraphicsPath FormaRedondeada(Rectangle r, int radio)
        {
            int d = radio * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            GraphicsPath p = new GraphicsPath();
            if (d <= 0)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // --------------------------------------------------------------- Idioma
    static class Loc
    {
        public static string Idioma = "es";

        public static string T(string es, string en)
        {
            return Idioma == "en" ? en : es;
        }

        public static string Titulo
        {
            get { return T("Sonidos de Entrada", "Input Sounds"); }
        }

        public static string NombreEvento(string id)
        {
            switch (id)
            {
                case "clic_izquierdo": return T("Clic izquierdo", "Left click");
                case "clic_derecho": return T("Clic derecho", "Right click");
                case "clic_medio": return T("Clic medio", "Middle click");
                case "rueda_arriba": return T("Rueda hacia arriba", "Scroll up");
                case "rueda_abajo": return T("Rueda hacia abajo", "Scroll down");
                default: return id;
            }
        }
    }

    // ------------------------------------------------------- Nombres de teclas
    static class Teclas
    {
        [DllImport("user32.dll")]
        static extern uint MapVirtualKey(uint uCode, uint uMapType);

        // Se guarda el codigo virtual exacto: Mayus, Ctrl y Alt izquierdos y
        // derechos son teclas independientes en el teclado visual.
        public static int Normalizar(int vk)
        {
            return vk;
        }

        public static bool EsValida(int vk)
        {
            int n = Normalizar(vk);
            return n > 0 && n < 255;
        }

        // Con Bloq Num desactivado, las teclas del bloque numerico envian
        // codigos de navegacion (Num 8 -> flecha arriba, por ejemplo). El
        // scancode sin prefijo extendido identifica la tecla fisica para que
        // conserve su sonido propio aunque Bloq Num cambie de estado.
        public static int VkFisico(int vk, int scan, uint flags)
        {
            if ((flags & 0x01) == 0)
            {
                switch (scan)
                {
                    case 0x47: return 0x67; // Num 7 / Inicio
                    case 0x48: return 0x68; // Num 8 / Arriba
                    case 0x49: return 0x69; // Num 9 / RePag
                    case 0x4B: return 0x64; // Num 4 / Izquierda
                    case 0x4C: return 0x65; // Num 5
                    case 0x4D: return 0x66; // Num 6 / Derecha
                    case 0x4F: return 0x61; // Num 1 / Fin
                    case 0x50: return 0x62; // Num 2 / Abajo
                    case 0x51: return 0x63; // Num 3 / AvPag
                    case 0x52: return 0x60; // Num 0 / Insert
                    case 0x53: return 0x6E; // Num . / Supr
                }
            }
            return vk;
        }

        // Codigo virtual que produce una tecla fisica (scancode) en la
        // distribucion activa. Si la tecla no existe, se usa el de respaldo.
        public static int VkDeScan(int scan, int vkRespaldo)
        {
            uint vk = MapVirtualKey((uint)scan, 1);
            if (vk == 0) return Normalizar(vkRespaldo);
            return Normalizar((int)vk);
        }

        // Caracter que muestra la tecla en la distribucion activa (sin Shift).
        public static string EtiquetaDeVk(int vk, string respaldo)
        {
            uint ch = MapVirtualKey((uint)vk, 2);
            char c = (char)(ch & 0xFFFF);
            if (c == '\0' || char.IsControl(c) || char.IsWhiteSpace(c)) return respaldo;
            return char.ToUpperInvariant(c).ToString();
        }

        public static string Nombre(int vk)
        {
            int n = Normalizar(vk);
            if (n >= 0x30 && n <= 0x39) return ((char)n).ToString();
            if (n >= 0x41 && n <= 0x5A) return ((char)n).ToString();
            if (n >= 0x60 && n <= 0x69) return Loc.T("Num ", "Num ") + (n - 0x60);
            if (n >= 0x70 && n <= 0x87) return "F" + (n - 0x6F);
            switch (n)
            {
                case 0x08: return Loc.T("Retroceso", "Backspace");
                case 0x09: return "Tab";
                case 0x0D: return Loc.T("Intro", "Enter");
                case 0x10: return Loc.T("May\u00FAs", "Shift");
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x13: return Loc.T("Pausa", "Pause");
                case 0x14: return Loc.T("Bloq May\u00FAs", "Caps Lock");
                case 0x1B: return "Esc";
                case 0x20: return Loc.T("Espacio", "Space");
                case 0x21: return Loc.T("ReP\u00E1g", "Page Up");
                case 0x22: return Loc.T("AvP\u00E1g", "Page Down");
                case 0x23: return Loc.T("Fin", "End");
                case 0x24: return Loc.T("Inicio", "Home");
                case 0x25: return "\u2190";
                case 0x26: return "\u2191";
                case 0x27: return "\u2192";
                case 0x28: return "\u2193";
                case 0x2C: return Loc.T("Impr Pant", "Print Screen");
                case 0x2D: return "Insert";
                case 0x2E: return Loc.T("Supr", "Delete");
                case 0x5B:
                case 0x5C: return "Win";
                case 0x5D: return Loc.T("Men\u00FA", "Menu");
                case 0x5F: return Loc.T("Suspender", "Sleep");
                case 0x6A: return "Num *";
                case 0x6B: return "Num +";
                case 0x6C: return "Num ,";
                case 0x6D: return "Num -";
                case 0x6E: return "Num .";
                case 0x6F: return "Num /";
                case 0x90: return Loc.T("Bloq Num", "Num Lock");
                case 0x91: return Loc.T("Bloq Despl", "Scroll Lock");
                case 0xA0: return Loc.T("May\u00FAs izq", "Left Shift");
                case 0xA1: return Loc.T("May\u00FAs der", "Right Shift");
                case 0xA2: return Loc.T("Ctrl izq", "Left Ctrl");
                case 0xA3: return Loc.T("Ctrl der", "Right Ctrl");
                case 0xA4: return Loc.T("Alt izq", "Left Alt");
                case 0xA5: return Loc.T("Alt der", "Right Alt");
                case 0xA6: return Loc.T("Atr\u00E1s", "Back");
                case 0xA7: return Loc.T("Avanzar", "Forward");
                case 0xA8: return Loc.T("Actualizar", "Refresh");
                case 0xA9: return Loc.T("Detener", "Stop");
                case 0xAA: return Loc.T("Buscar", "Search");
                case 0xAB: return Loc.T("Favoritos", "Favorites");
                case 0xAC: return Loc.T("Inicio", "Home");
                case 0xAD: return Loc.T("Silencio", "Mute");
                case 0xAE: return Loc.T("Volumen -", "Volume Down");
                case 0xAF: return Loc.T("Volumen +", "Volume Up");
                case 0xB0: return Loc.T("Siguiente pista", "Next Track");
                case 0xB1: return Loc.T("Pista anterior", "Previous Track");
                case 0xB2: return Loc.T("Detener", "Stop");
                case 0xB3: return Loc.T("Reproducir/Pausa", "Play/Pause");
            }
            // Teclas de signos: mostrar el caracter de la distribucion activa.
            uint ch = MapVirtualKey((uint)n, 2);
            char c = (char)(ch & 0xFFFF);
            if (!char.IsControl(c) && c != '\0') return char.ToUpperInvariant(c).ToString();
            return Loc.T("Tecla ", "Key ") + n.ToString("X2");
        }
    }

    // ------------------------------------------------------------ P/Invoke
    static class Nativo
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("shcore.dll")]
        public static extern int SetProcessDpiAwareness(int value);

        // Mantiene el proceso como no consciente del DPI desde el arranque.
        // Al cargar WPF (MediaPlayer) se cambiaria la conciencia DPI a mitad de
        // sesion y WinForms encogeria las ventanas abiertas.
        public static void FijarSinConcienciaDpi()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-1))) return;
            }
            catch { }
            try { SetProcessDpiAwareness(0); } catch { }
        }

        public const int WM_MOSTRAR_APP = 0x8001;
        public const uint GA_ROOT = 2;

        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;

        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;

        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONDBLCLK = 0x0203;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONDBLCLK = 0x0206;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONDBLCLK = 0x0209;
        public const int WM_MOUSEWHEEL = 0x020A;

        public delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        public static bool HayBotonRatonPresionado()
        {
            return (GetAsyncKeyState(0x01) & 0x8000) != 0 ||
                   (GetAsyncKeyState(0x02) & 0x8000) != 0 ||
                   (GetAsyncKeyState(0x04) & 0x8000) != 0;
        }
    }

    // ------------------------------------------------------------------ Datos
    class Evento
    {
        public string Id;
        public string Nombre;
        public string Ruta;
        public bool Activo;

        public Evento(string id, string nombre, string ruta, bool activo)
        {
            Id = id;
            Nombre = nombre;
            Ruta = ruta;
            Activo = activo;
        }
    }

    // ----------------------------------------------------------- Interruptor
    class ToggleSwitch : Control
    {
        bool encendido;
        public event EventHandler EncendidoCambiado;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(44, 24);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        public bool Encendido
        {
            get { return encendido; }
            set
            {
                if (encendido == value) return;
                encendido = value;
                Invalidate();
                if (EncendidoCambiado != null) EncendidoCambiado(this, EventArgs.Empty);
            }
        }

        public void Establecer(bool valor)
        {
            encendido = valor;
            Invalidate();
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Encendido = !Encendido;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            Rectangle pista = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath forma = Dibujo.FormaRedondeada(pista, (Height - 1) / 2))
            using (SolidBrush relleno = new SolidBrush(encendido ? Color.FromArgb(34, 197, 94) : Color.FromArgb(203, 213, 225)))
            {
                g.FillPath(relleno, forma);
            }

            int d = Height - 7;
            int y = (Height - d) / 2;
            int x = encendido ? Width - 1 - d - 3 : 3;
            using (SolidBrush sombra = new SolidBrush(Color.FromArgb(36, 0, 0, 0)))
                g.FillEllipse(sombra, x, y + 1, d, d);
            using (SolidBrush perilla = new SolidBrush(Color.White))
                g.FillEllipse(perilla, x, y, d, d);
        }
    }

    // ------------------------------------------------------- Barra de volumen
    class SliderVolumen : Control
    {
        const int MINIMO = 0;
        const int MAXIMO = 200;
        const int MARGEN = 10;

        int valor = 100;
        bool arrastrando;
        bool sobre;
        bool enfocado;

        public event EventHandler ValorCambiado;
        public event EventHandler ValorFinalizado;

        public SliderVolumen()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(108, 24);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Slider;
        }

        public int Valor
        {
            get { return valor; }
            set
            {
                int v = value;
                if (v < MINIMO) v = MINIMO;
                if (v > MAXIMO) v = MAXIMO;
                if (v == valor) return;
                valor = v;
                Invalidate();
                if (ValorCambiado != null) ValorCambiado(this, EventArgs.Empty);
            }
        }

        // Cambia el valor sin disparar eventos (para cargar la configuracion).
        public void Establecer(int v)
        {
            if (v < MINIMO) v = MINIMO;
            if (v > MAXIMO) v = MAXIMO;
            valor = v;
            Invalidate();
        }

        int XDeValor()
        {
            int ancho = Width - MARGEN * 2;
            if (ancho <= 0) return MARGEN;
            return MARGEN + (int)Math.Round((double)(valor - MINIMO) * ancho / (MAXIMO - MINIMO));
        }

        void ValorDesdeX(int x)
        {
            int ancho = Width - MARGEN * 2;
            if (ancho <= 0) return;
            double f = (double)(x - MARGEN) / ancho;
            if (f < 0) f = 0;
            if (f > 1) f = 1;
            int v = (int)Math.Round(MINIMO + f * (MAXIMO - MINIMO));
            // Pasos de 5: asi es facil dejar 100, 150 o 200.
            v = (int)Math.Round(v / 5.0) * 5;
            Valor = v;
        }

        void AvisarFinal()
        {
            if (ValorFinalizado != null) ValorFinalizado(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int centroY = Height / 2;
            int x0 = MARGEN;
            int x1 = Width - MARGEN;
            int ancho = x1 - x0;
            int grosor = 5;
            int y = centroY - grosor / 2;

            if (enfocado)
            {
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(40, 79, 70, 229)))
                    g.FillEllipse(halo, XDeValor() - 13, centroY - 13, 26, 26);
            }

            using (GraphicsPath pista = Dibujo.FormaRedondeada(new Rectangle(x0, y, ancho, grosor), grosor / 2))
            using (SolidBrush fondo = new SolidBrush(Color.FromArgb(226, 232, 240)))
                g.FillPath(fondo, pista);

            int xValor = XDeValor();
            int xMedio = x0 + ancho / 2;
            int xNormal = Math.Min(xValor, xMedio);
            if (xNormal > x0)
            {
                using (GraphicsPath relleno = Dibujo.FormaRedondeada(
                    new Rectangle(x0, y, xNormal - x0, grosor), grosor / 2))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(79, 70, 229)))
                    g.FillPath(br, relleno);
            }
            if (xValor > xMedio)
            {
                using (GraphicsPath refuerzo = Dibujo.FormaRedondeada(
                    new Rectangle(xMedio, y, xValor - xMedio, grosor), grosor / 2))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(245, 158, 11)))
                    g.FillPath(br, refuerzo);
            }

            // Marca del 100 %: referencia entre volumen normal y refuerzo.
            using (Pen marca = new Pen(Color.FromArgb(190, 255, 255, 255), 1.5f))
                g.DrawLine(marca, xMedio, y - 2, xMedio, y + grosor + 1);

            int d = sobre || arrastrando ? 16 : 14;
            int tx = xValor - d / 2;
            int ty = centroY - d / 2;
            using (SolidBrush sombra = new SolidBrush(Color.FromArgb(35, 15, 23, 42)))
                g.FillEllipse(sombra, tx, ty + 1, d, d);
            using (SolidBrush perilla = new SolidBrush(Color.White))
                g.FillEllipse(perilla, tx, ty, d, d);
            Color borde = valor > 100 ? Color.FromArgb(245, 158, 11) : Color.FromArgb(79, 70, 229);
            using (Pen p = new Pen(borde, 2f))
                g.DrawEllipse(p, tx, ty, d - 1, d - 1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            arrastrando = true;
            Capture = true;
            Focus();
            ValorDesdeX(e.X);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (arrastrando)
            {
                ValorDesdeX(e.X);
                return;
            }
            bool dentro = e.X >= MARGEN - 8 && e.X <= Width - MARGEN + 8;
            if (dentro != sobre)
            {
                sobre = dentro;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !arrastrando) return;
            arrastrando = false;
            Capture = false;
            Invalidate();
            AvisarFinal();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!arrastrando && sobre)
            {
                sobre = false;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Valor = valor + (e.Delta > 0 ? 5 : -5);
            AvisarFinal();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Home:
                case Keys.End:
                    return true;
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int nuevo = valor;
            switch (e.KeyCode)
            {
                case Keys.Left:
                case Keys.Down: nuevo -= 5; break;
                case Keys.Right:
                case Keys.Up: nuevo += 5; break;
                case Keys.PageDown: nuevo -= 10; break;
                case Keys.PageUp: nuevo += 10; break;
                case Keys.Home: nuevo = MINIMO; break;
                case Keys.End: nuevo = MAXIMO; break;
                default: return;
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            Valor = nuevo;
            AvisarFinal();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            enfocado = true;
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            enfocado = false;
            Invalidate();
        }
    }

    // ------------------------------------------------------------- Fila/card
    class FilaEvento : Panel
    {
        public readonly Evento Evento;
        readonly VentanaPrincipal ventana;
        readonly ToolTip tip;
        readonly ToggleSwitch interruptor;
        readonly Label lblNombre;
        readonly Label lblArchivo;
        readonly Button btnElegir;
        readonly Button btnProbar;

        public FilaEvento(Evento ev, VentanaPrincipal ventana, ToolTip tip)
        {
            Evento = ev;
            this.ventana = ventana;
            this.tip = tip;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(592, 62);
            Region = new Region(Dibujo.FormaRedondeada(new Rectangle(0, 0, Width, Height), 12));
            AllowDrop = true;

            interruptor = new ToggleSwitch();
            interruptor.Location = new Point(16, 19);
            interruptor.Establecer(ev.Activo);
            interruptor.EncendidoCambiado += delegate
            {
                Evento.Activo = interruptor.Encendido;
                ventana.AlCambiarEvento();
            };
            Controls.Add(interruptor);

            lblNombre = new Label();
            lblNombre.AutoSize = true;
            lblNombre.Location = new Point(73, 10);
            lblNombre.Font = new Font("Segoe UI", 10.25f, FontStyle.Bold);
            lblNombre.ForeColor = Color.FromArgb(15, 23, 42);
            lblNombre.BackColor = Color.White;
            lblNombre.Text = ev.Nombre;
            Controls.Add(lblNombre);

            lblArchivo = new Label();
            lblArchivo.AutoSize = false;
            lblArchivo.AutoEllipsis = true;
            lblArchivo.Location = new Point(74, 33);
            lblArchivo.Size = new Size(318, 18);
            lblArchivo.Font = new Font("Segoe UI", 8.25f);
            lblArchivo.ForeColor = Color.FromArgb(100, 116, 139);
            lblArchivo.BackColor = Color.White;
            lblArchivo.TextAlign = ContentAlignment.MiddleLeft;
            lblArchivo.UseMnemonic = false;
            Controls.Add(lblArchivo);

            btnElegir = new Button();
            btnElegir.Location = new Point(404, 16);
            btnElegir.Size = new Size(96, 30);
            btnElegir.Text = Loc.T("Elegir\u2026", "Choose\u2026");
            btnElegir.FlatStyle = FlatStyle.Flat;
            btnElegir.FlatAppearance.BorderSize = 0;
            btnElegir.FlatAppearance.MouseOverBackColor = Color.FromArgb(224, 231, 255);
            btnElegir.FlatAppearance.MouseDownBackColor = Color.FromArgb(199, 210, 254);
            btnElegir.BackColor = Color.FromArgb(238, 242, 255);
            btnElegir.ForeColor = Color.FromArgb(67, 56, 202);
            btnElegir.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnElegir.UseVisualStyleBackColor = false;
            btnElegir.TabStop = false;
            btnElegir.Cursor = Cursors.Hand;
            btnElegir.Click += delegate { ventana.ElegirSonido(Evento); };
            Controls.Add(btnElegir);

            btnProbar = new Button();
            btnProbar.Location = new Point(508, 16);
            btnProbar.Size = new Size(70, 30);
            btnProbar.Text = Loc.T("Probar", "Test");
            btnProbar.FlatStyle = FlatStyle.Flat;
            btnProbar.FlatAppearance.BorderSize = 0;
            btnProbar.FlatAppearance.MouseOverBackColor = Color.FromArgb(226, 232, 240);
            btnProbar.FlatAppearance.MouseDownBackColor = Color.FromArgb(203, 213, 225);
            btnProbar.BackColor = Color.FromArgb(241, 245, 249);
            btnProbar.ForeColor = Color.FromArgb(51, 65, 85);
            btnProbar.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnProbar.UseVisualStyleBackColor = false;
            btnProbar.TabStop = false;
            btnProbar.Cursor = Cursors.Hand;
            btnProbar.Click += delegate { ventana.ProbarEvento(Evento); };
            btnProbar.MouseEnter += delegate { ventana.CursorSobreProbar(true); };
            btnProbar.MouseLeave += delegate { ventana.CursorSobreProbar(false); };
            Controls.Add(btnProbar);

            tip.SetToolTip(btnElegir, Loc.T("Elegir un archivo de sonido para esta acci\u00F3n", "Choose a sound file for this action"));
            tip.SetToolTip(btnProbar, Loc.T("Escuchar el sonido asignado", "Play the assigned sound"));

            PermitirArrastrar(this);
            PermitirArrastrar(lblNombre);
            PermitirArrastrar(lblArchivo);
            PermitirArrastrar(btnElegir);
            PermitirArrastrar(btnProbar);
        }

        void PermitirArrastrar(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += ArrastrarEntrar;
            c.DragDrop += SoltarArchivo;
        }

        void ArrastrarEntrar(object sender, DragEventArgs e)
        {
            e.Effect = DragDropEffects.None;
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] archivos = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (archivos == null) return;
            foreach (string a in archivos)
            {
                if (ventana.EsAudio(a))
                {
                    e.Effect = DragDropEffects.Copy;
                    break;
                }
            }
        }

        void SoltarArchivo(object sender, DragEventArgs e)
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] archivos = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (archivos == null) return;
            foreach (string a in archivos)
            {
                if (ventana.EsAudio(a))
                {
                    ventana.AsignarSonido(Evento, a);
                    break;
                }
            }
        }

        public void AplicarIdioma()
        {
            Evento.Nombre = Loc.NombreEvento(Evento.Id);
            lblNombre.Text = Evento.Nombre;
            btnElegir.Text = Loc.T("Elegir\u2026", "Choose\u2026");
            btnProbar.Text = Loc.T("Probar", "Test");
            tip.SetToolTip(btnElegir, Loc.T("Elegir un archivo de sonido para esta acci\u00F3n", "Choose a sound file for this action"));
            tip.SetToolTip(btnProbar, Loc.T("Escuchar el sonido asignado", "Play the assigned sound"));
            ActualizarVista();
        }

        public void ActualizarVista()
        {
            interruptor.Establecer(Evento.Activo);
            string ruta = ventana.ResolverRuta(Evento.Ruta);
            if (ruta == null)
            {
                lblArchivo.Text = Loc.T("No se encuentra: ", "Not found: ") + Path.GetFileName(Evento.Ruta);
                lblArchivo.ForeColor = Color.FromArgb(220, 38, 38);
                tip.SetToolTip(lblArchivo, Loc.T("Archivo no encontrado: ", "File not found: ") + Evento.Ruta);
            }
            else
            {
                lblArchivo.Text = Path.GetFileName(ruta);
                lblArchivo.ForeColor = Color.FromArgb(100, 116, 139);
                tip.SetToolTip(lblArchivo, ruta);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath forma = Dibujo.FormaRedondeada(r, 12))
            {
                using (SolidBrush relleno = new SolidBrush(Color.White))
                    g.FillPath(relleno, forma);
                using (Pen borde = new Pen(Color.FromArgb(226, 232, 240), 1f))
                    g.DrawPath(borde, forma);
            }
        }
    }

    // ------------------------------------------------------------- Fila teclas
    class FilaTeclas : Panel
    {
        readonly VentanaPrincipal ventana;
        readonly Label lblNombre;
        readonly Label lblInfo;
        readonly Button btnTeclas;

        public FilaTeclas(VentanaPrincipal ventana, ToolTip tip)
        {
            this.ventana = ventana;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(592, 62);
            Region = new Region(Dibujo.FormaRedondeada(new Rectangle(0, 0, Width, Height), 12));

            lblNombre = new Label();
            lblNombre.AutoSize = true;
            lblNombre.Location = new Point(73, 10);
            lblNombre.Font = new Font("Segoe UI", 10.25f, FontStyle.Bold);
            lblNombre.ForeColor = Color.FromArgb(15, 23, 42);
            lblNombre.BackColor = Color.White;
            Controls.Add(lblNombre);

            lblInfo = new Label();
            lblInfo.AutoSize = false;
            lblInfo.AutoEllipsis = true;
            lblInfo.Location = new Point(74, 33);
            lblInfo.Size = new Size(378, 18);
            lblInfo.Font = new Font("Segoe UI", 8.25f);
            lblInfo.ForeColor = Color.FromArgb(100, 116, 139);
            lblInfo.BackColor = Color.White;
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.UseMnemonic = false;
            Controls.Add(lblInfo);

            btnTeclas = new Button();
            btnTeclas.Location = new Point(470, 16);
            btnTeclas.Size = new Size(106, 30);
            btnTeclas.FlatStyle = FlatStyle.Flat;
            btnTeclas.FlatAppearance.BorderSize = 0;
            btnTeclas.FlatAppearance.MouseOverBackColor = Color.FromArgb(224, 231, 255);
            btnTeclas.FlatAppearance.MouseDownBackColor = Color.FromArgb(199, 210, 254);
            btnTeclas.BackColor = Color.FromArgb(238, 242, 255);
            btnTeclas.ForeColor = Color.FromArgb(67, 56, 202);
            btnTeclas.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnTeclas.UseVisualStyleBackColor = false;
            btnTeclas.TabStop = false;
            btnTeclas.Cursor = Cursors.Hand;
            btnTeclas.Click += delegate { ventana.AbrirTeclas(); };
            Controls.Add(btnTeclas);
            tip.SetToolTip(btnTeclas, Loc.T("Abrir el teclado visual para elegir el sonido de cada tecla",
                                            "Open the visual keyboard to choose each key's sound"));
            AplicarIdioma();
        }

        public void AplicarIdioma()
        {
            lblNombre.Text = Loc.T("Teclas", "Keys");
            btnTeclas.Text = Loc.T("Teclas\u2026", "Keys\u2026");
            ActualizarVista();
        }

        public void ActualizarVista()
        {
            int asignadas = 0, silenciadas = 0;
            foreach (KeyValuePair<int, string> par in ventana.ObtenerTeclas())
            {
                if (string.IsNullOrEmpty(par.Value)) silenciadas++;
                else asignadas++;
            }
            if (asignadas == 0 && silenciadas == 0)
            {
                lblInfo.Text = Loc.T("Sin sonidos propios: todas las teclas est\u00E1n sin sonido",
                                     "No custom sounds: every key is silent");
            }
            else
            {
                string texto = Loc.T(
                    asignadas + (asignadas == 1 ? " tecla con sonido propio" : " teclas con sonido propio"),
                    asignadas + (asignadas == 1 ? " key with its own sound" : " keys with their own sounds"));
                if (silenciadas > 0)
                    texto += Loc.T(
                        " \u00B7 " + silenciadas + (silenciadas == 1 ? " silenciada" : " silenciadas"),
                        " \u00B7 " + silenciadas + " muted");
                lblInfo.Text = texto;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath forma = Dibujo.FormaRedondeada(r, 12))
            {
                using (SolidBrush relleno = new SolidBrush(Color.White))
                    g.FillPath(relleno, forma);
                using (Pen borde = new Pen(Color.FromArgb(226, 232, 240), 1f))
                    g.DrawPath(borde, forma);
            }
        }
    }

    // ------------------------------------------------------------ Ventana
    class VentanaPrincipal : Form
    {
        const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RUN_VALOR = "SonidosDeEntrada";

        static readonly string[] ExtensionesAudio =
            new string[] { ".wav", ".mp3", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus" };

        static readonly Color Fondo = Color.FromArgb(241, 245, 249);
        static readonly Color Acento = Color.FromArgb(79, 70, 229);
        static readonly Color TextoPrincipal = Color.FromArgb(15, 23, 42);
        static readonly Color TextoSecundario = Color.FromArgb(100, 116, 139);
        static readonly Color BordeSuave = Color.FromArgb(226, 232, 240);
        static readonly uint IdProceso = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        readonly string carpetaBase;
        readonly string rutaConfig;
        readonly bool arrancarMinimizado;
        readonly List<Evento> eventos = new List<Evento>();
        readonly Dictionary<string, Evento> porId = new Dictionary<string, Evento>();
        readonly Dictionary<string, FilaEvento> filas = new Dictionary<string, FilaEvento>();
        FilaTeclas filaTeclas;
        readonly Dictionary<int, string> teclasPorVk = new Dictionary<int, string>();
        readonly HashSet<int> teclasPulsadas = new HashSet<int>();

        bool activado = true;
        int volumen = 100;
        bool cargandoInicio = false;
        bool salirDeVerdad = false;
        bool avisoBandejaMostrado = false;
        bool cursorSobreProbar = false;
        bool menuBandejaArmado = false;
        bool capturandoTecla = false;
        bool pausarTeclado = false;
        bool dialogoTeclasAbierto = false;
        string aviso = null;
        Color avisoColor = Color.FromArgb(220, 38, 38);

        IntPtr hMouse = IntPtr.Zero;
        IntPtr hTeclado = IntPtr.Zero;
        Nativo.LowLevelProc mouseProc;
        Nativo.LowLevelProc tecladoProc;

        Panel pnlHeader;
        Panel pnlToolbar;
        Label lblEstado;
        Label lblEstadoSub;
        Label lblSeccion;
        Label lblPie;
        Label lblIdioma;
        Label lblActivar;
        Label lblVolumen;
        Label lblVolumenPct;
        ToggleSwitch interruptorGlobal;
        SliderVolumen sliderVolumen;
        ComboBox cboIdioma;
        Button btnUnSonido;
        CheckBox chkInicio;
        Timer timerAviso;
        Timer timerMenuBandeja;
        ToolTip tooltip;
        NotifyIcon notifyIcon;
        ContextMenuStrip menuBandeja;
        ToolStripMenuItem menuAbrir;
        ToolStripMenuItem menuActivar;
        ToolStripMenuItem menuUnSonido;
        ToolStripMenuItem menuInicio;
        ToolStripMenuItem menuSalir;
        System.Threading.EventWaitHandle eventoInstancia;
        System.Threading.Thread hiloInstancia;

        public VentanaPrincipal(bool iniciarMinimizado)
        {
            arrancarMinimizado = iniciarMinimizado;
            carpetaBase = AppDomain.CurrentDomain.BaseDirectory;
            rutaConfig = Path.Combine(carpetaBase, "config.txt");

            Text = "Sonidos de Entrada";
            ClientSize = new Size(640, 632);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Fondo;
            Font = new Font("Segoe UI", 9f);
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            AudioEngine.Error = delegate(string detalle)
            {
                MostrarAviso(Loc.T("No se pudo reproducir el sonido", "The sound could not be played"));
            };

            DefinirEventos();
            CargarConfig();
            try
            {
                eventoInstancia = new System.Threading.EventWaitHandle(
                    false, System.Threading.EventResetMode.AutoReset, Program.NOMBRE_EVENTO);
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo crear el evento de instancia: " + ex.Message);
            }
            foreach (Evento ev in eventos) ev.Nombre = Loc.NombreEvento(ev.Id);
            Text = Loc.Titulo;
            if (arrancarMinimizado)
            {
                ShowInTaskbar = false;
                WindowState = FormWindowState.Minimized;
            }
            ConstruirUI();
            AplicarIdioma();
            Log.Escribir("Aplicacion creada");
        }

        // ------------------------------------------------------- configuracion
        void DefinirEventos()
        {
            eventos.Add(new Evento("clic_izquierdo", "Clic izquierdo", @"sonidos\clic_izquierdo.wav", false));
            eventos.Add(new Evento("clic_derecho", "Clic derecho", @"sonidos\clic_derecho.wav", true));
            eventos.Add(new Evento("clic_medio", "Clic medio", @"sonidos\clic_medio.wav", false));
            eventos.Add(new Evento("rueda_arriba", "Rueda hacia arriba", @"sonidos\rueda_arriba.wav", false));
            eventos.Add(new Evento("rueda_abajo", "Rueda hacia abajo", @"sonidos\rueda_abajo.wav", false));
            foreach (Evento ev in eventos) porId[ev.Id] = ev;
        }

        void CargarConfig()
        {
            try
            {
                if (!File.Exists(rutaConfig)) return;
                foreach (string linea in File.ReadAllLines(rutaConfig, Encoding.UTF8))
                {
                    string l = linea.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    string[] partes = l.Split(new char[] { '|' }, 3);
                    if (partes.Length < 3) continue;
                    if (partes[0] == "@ajustes")
                    {
                        activado = partes[1] == "1";
                        string[] ajustes = partes[2].Split(new char[] { '|' });
                        Loc.Idioma = ajustes[0].Trim().ToLowerInvariant() == "en" ? "en" : "es";
                        int vol;
                        if (ajustes.Length > 1 && int.TryParse(ajustes[1].Trim(), out vol))
                        {
                            if (vol < 0) vol = 0;
                            if (vol > 200) vol = 200;
                            volumen = vol;
                        }
                        continue;
                    }
                    if (partes[0] == "@tecla")
                    {
                        int vk;
                        if (int.TryParse(partes[1].Trim(), out vk) && Teclas.EsValida(vk))
                        {
                            string valor = partes[2];
                            // Ruta vacia = tecla silenciada por completo.
                            if (valor.Trim().Length == 0) valor = "";
                            teclasPorVk[Teclas.Normalizar(vk)] = valor;
                        }
                        continue;
                    }
                    Evento ev;
                    if (!porId.TryGetValue(partes[0], out ev)) continue;
                    ev.Activo = partes[1] == "1";
                    if (partes[2].Length > 0) ev.Ruta = partes[2];
                }
            }
            catch (Exception ex)
            {
                Log.Escribir("Error leyendo config: " + ex.Message);
            }
        }

        void GuardarConfig()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Sonidos de Entrada configuration");
                sb.AppendLine("# Format: @settings|enabled(1/0)|language(es/en)|volume(0-200)");
                sb.AppendLine("#         id|enabled(1/0)|sound_path");
                sb.AppendLine("#         @tecla|virtual_key|sound_path   (per-key sound; keys without a line stay silent)");
                sb.AppendLine("#         @tecla|virtual_key|              (empty sound_path mutes the key)");
                sb.Append("@ajustes|").Append(activado ? '1' : '0').Append('|')
                  .Append(Loc.Idioma).Append('|').Append(volumen).AppendLine();
                foreach (Evento ev in eventos)
                {
                    sb.Append(ev.Id).Append('|').Append(ev.Activo ? '1' : '0').Append('|')
                      .Append(Relativizar(ev.Ruta)).AppendLine();
                }
                List<int> claves = new List<int>(teclasPorVk.Keys);
                claves.Sort();
                foreach (int vk in claves)
                {
                    sb.Append("@tecla|").Append(vk).Append('|')
                      .Append(Relativizar(teclasPorVk[vk])).AppendLine();
                }
                File.WriteAllText(rutaConfig, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Escribir("Error guardando config: " + ex.Message);
            }
        }

        public void AlCambiarEvento()
        {
            GuardarConfig();
            Log.Escribir("Evento cambiado");
        }

        string Relativizar(string ruta)
        {
            try
            {
                if (string.IsNullOrEmpty(ruta)) return ruta;
                string full = Path.IsPathRooted(ruta)
                    ? Path.GetFullPath(ruta)
                    : Path.GetFullPath(Path.Combine(carpetaBase, ruta));
                string baseDir = Path.GetFullPath(carpetaBase);
                if (!baseDir.EndsWith(Path.DirectorySeparatorChar.ToString())) baseDir += Path.DirectorySeparatorChar;
                if (full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) return full.Substring(baseDir.Length);
                return full;
            }
            catch { return ruta; }
        }

        public string ResolverRuta(string ruta)
        {
            try
            {
                if (string.IsNullOrEmpty(ruta)) return null;
                string full = Path.IsPathRooted(ruta) ? ruta : Path.Combine(carpetaBase, ruta);
                full = Path.GetFullPath(full);
                return File.Exists(full) ? full : null;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------- interfaz
        void ConstruirUI()
        {
            tooltip = new ToolTip();
            tooltip.AutoPopDelay = 8000;
            tooltip.InitialDelay = 400;
            tooltip.ReshowDelay = 100;

            timerAviso = new Timer();
            timerAviso.Interval = 5000;
            timerAviso.Tick += delegate
            {
                timerAviso.Stop();
                aviso = null;
                ActualizarSubtitulo();
            };

            pnlHeader = new Panel();
            pnlHeader.Location = new Point(0, 0);
            pnlHeader.Size = new Size(640, 88);
            pnlHeader.Paint += PintarHeader;
            Controls.Add(pnlHeader);

            lblIdioma = new Label();
            lblIdioma.AutoSize = true;
            lblIdioma.Font = new Font("Segoe UI", 8.25f, FontStyle.Bold);
            lblIdioma.ForeColor = Color.FromArgb(224, 231, 255);
            lblIdioma.BackColor = Color.Transparent;
            lblIdioma.Text = Loc.T("Idioma", "Language");
            lblIdioma.Location = new Point(508 - lblIdioma.Width, 17);
            pnlHeader.Controls.Add(lblIdioma);

            cboIdioma = new ComboBox();
            cboIdioma.DropDownStyle = ComboBoxStyle.DropDownList;
            cboIdioma.FlatStyle = FlatStyle.Flat;
            cboIdioma.Font = new Font("Segoe UI", 9f);
            cboIdioma.BackColor = Color.White;
            cboIdioma.ForeColor = TextoPrincipal;
            cboIdioma.Location = new Point(516, 12);
            cboIdioma.Size = new Size(104, 24);
            cboIdioma.Items.Add("Espa\u00F1ol");
            cboIdioma.Items.Add("English");
            cboIdioma.SelectedIndex = Loc.Idioma == "en" ? 1 : 0;
            cboIdioma.SelectedIndexChanged += delegate
            {
                CambiarIdioma(cboIdioma.SelectedIndex == 1 ? "en" : "es");
            };
            pnlHeader.Controls.Add(cboIdioma);
            tooltip.SetToolTip(cboIdioma, Loc.T("Cambiar el idioma de la aplicaci\u00F3n", "Change the application language"));

            pnlToolbar = new Panel();
            pnlToolbar.Location = new Point(0, 88);
            pnlToolbar.Size = new Size(640, 56);
            pnlToolbar.BackColor = Color.White;
            pnlToolbar.Paint += PintarToolbar;
            Controls.Add(pnlToolbar);

            lblEstado = new Label();
            lblEstado.AutoSize = true;
            lblEstado.Location = new Point(46, 8);
            lblEstado.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            lblEstado.ForeColor = TextoPrincipal;
            lblEstado.BackColor = Color.White;
            pnlToolbar.Controls.Add(lblEstado);

            lblEstadoSub = new Label();
            lblEstadoSub.AutoSize = false;
            lblEstadoSub.AutoEllipsis = true;
            lblEstadoSub.Location = new Point(46, 29);
            lblEstadoSub.Size = new Size(240, 18);
            lblEstadoSub.Font = new Font("Segoe UI", 8.25f);
            lblEstadoSub.ForeColor = TextoSecundario;
            lblEstadoSub.BackColor = Color.White;
            lblEstadoSub.TextAlign = ContentAlignment.MiddleLeft;
            lblEstadoSub.UseMnemonic = false;
            pnlToolbar.Controls.Add(lblEstadoSub);

            lblActivar = new Label();
            lblActivar.AutoSize = true;
            lblActivar.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lblActivar.ForeColor = TextoSecundario;
            lblActivar.BackColor = Color.White;
            lblActivar.Text = Loc.T("Activar", "Enable");
            pnlToolbar.Controls.Add(lblActivar);

            interruptorGlobal = new ToggleSwitch();
            interruptorGlobal.Location = new Point(564, 14);
            interruptorGlobal.Size = new Size(52, 28);
            interruptorGlobal.Establecer(activado);
            interruptorGlobal.EncendidoCambiado += delegate { EstablecerActivado(interruptorGlobal.Encendido); };
            pnlToolbar.Controls.Add(interruptorGlobal);
            lblActivar.Location = new Point(556 - lblActivar.Width, 18);

            lblVolumen = new Label();
            lblVolumen.AutoSize = true;
            lblVolumen.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lblVolumen.ForeColor = TextoSecundario;
            lblVolumen.BackColor = Color.White;
            lblVolumen.Text = Loc.T("Volumen", "Volume");
            pnlToolbar.Controls.Add(lblVolumen);

            sliderVolumen = new SliderVolumen();
            sliderVolumen.Location = new Point(352, 16);
            sliderVolumen.Size = new Size(100, 24);
            sliderVolumen.AccessibleName = Loc.T("Volumen", "Volume");
            sliderVolumen.Establecer(volumen);
            sliderVolumen.ValorCambiado += delegate { AplicarVolumen(sliderVolumen.Valor, false); };
            sliderVolumen.ValorFinalizado += delegate { AplicarVolumen(sliderVolumen.Valor, true); };
            pnlToolbar.Controls.Add(sliderVolumen);
            tooltip.SetToolTip(sliderVolumen, Loc.T(
                "Volumen del sonido. Arrastra hasta 200 % para subirlo m\u00E1s.",
                "Sound volume. Drag up to 200% to make it louder."));

            lblVolumenPct = new Label();
            lblVolumenPct.AutoSize = false;
            lblVolumenPct.Location = new Point(458, 19);
            lblVolumenPct.Size = new Size(42, 18);
            lblVolumenPct.TextAlign = ContentAlignment.MiddleLeft;
            lblVolumenPct.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lblVolumenPct.ForeColor = Acento;
            lblVolumenPct.BackColor = Color.White;
            lblVolumenPct.Text = volumen + "%";
            pnlToolbar.Controls.Add(lblVolumenPct);
            lblVolumen.Location = new Point(344 - lblVolumen.Width, 19);
            AplicarVolumen(volumen, false);

            lblSeccion = new Label();
            lblSeccion.AutoSize = true;
            lblSeccion.Location = new Point(27, 154);
            lblSeccion.Text = Loc.T("\u00BFQU\u00C9 DEBE SONAR?", "WHAT SHOULD PLAY?");
            lblSeccion.Font = new Font("Segoe UI", 8.25f, FontStyle.Bold);
            lblSeccion.ForeColor = TextoSecundario;
            lblSeccion.BackColor = Fondo;
            Controls.Add(lblSeccion);

            btnUnSonido = new Button();
            btnUnSonido.Location = new Point(444, 147);
            btnUnSonido.Size = new Size(172, 28);
            btnUnSonido.Text = Loc.T("Un sonido para todo", "One sound for all");
            btnUnSonido.FlatStyle = FlatStyle.Flat;
            btnUnSonido.FlatAppearance.BorderSize = 0;
            btnUnSonido.FlatAppearance.MouseOverBackColor = Color.FromArgb(224, 231, 255);
            btnUnSonido.FlatAppearance.MouseDownBackColor = Color.FromArgb(199, 210, 254);
            btnUnSonido.BackColor = Color.FromArgb(238, 242, 255);
            btnUnSonido.ForeColor = Color.FromArgb(67, 56, 202);
            btnUnSonido.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnUnSonido.UseVisualStyleBackColor = false;
            btnUnSonido.TabStop = false;
            btnUnSonido.Cursor = Cursors.Hand;
            btnUnSonido.Click += delegate { ElegirSonidoParaTodo(); };
            Controls.Add(btnUnSonido);
            tooltip.SetToolTip(btnUnSonido, Loc.T("Elegir un sonido y aplicarlo a todos los botones del rat\u00F3n",
                                                 "Choose one sound and apply it to every mouse button"));

            int y = 176;
            foreach (Evento ev in eventos)
            {
                FilaEvento fila = new FilaEvento(ev, this, tooltip);
                fila.Location = new Point(24, y);
                Controls.Add(fila);
                filas[ev.Id] = fila;
                fila.ActualizarVista();
                y += 70;
            }
            filaTeclas = new FilaTeclas(this, tooltip);
            filaTeclas.Location = new Point(24, y);
            Controls.Add(filaTeclas);

            chkInicio = new CheckBox();
            chkInicio.AutoSize = true;
            chkInicio.Location = new Point(24, 601);
            chkInicio.Text = Loc.T("Iniciar con Windows", "Start with Windows");
            chkInicio.Font = new Font("Segoe UI", 8.5f);
            chkInicio.ForeColor = Color.FromArgb(71, 85, 105);
            chkInicio.BackColor = Fondo;
            chkInicio.Cursor = Cursors.Hand;
            chkInicio.UseVisualStyleBackColor = false;
            cargandoInicio = true;
            chkInicio.Checked = EstaEnInicio();
            cargandoInicio = false;
            chkInicio.CheckedChanged += chkInicio_CheckedChanged;
            Controls.Add(chkInicio);

            lblPie = new Label();
            lblPie.AutoSize = true;
            lblPie.Text = Loc.T("Arrastra un audio a una fila  \u00B7  WAV, MP3, WMA, M4A, FLAC u OGG",
                                "Drag audio onto a row  \u00B7  WAV, MP3, WMA, M4A, FLAC or OGG");
            lblPie.Font = new Font("Segoe UI", 8f);
            lblPie.ForeColor = TextoSecundario;
            lblPie.BackColor = Fondo;
            Controls.Add(lblPie);
            lblPie.Location = new Point(616 - lblPie.Width, 603);

            menuBandeja = new ContextMenuStrip();
            timerMenuBandeja = new Timer();
            timerMenuBandeja.Interval = 30;
            timerMenuBandeja.Tick += delegate { VigilarMenuBandeja(); };
            menuBandeja.Closed += delegate
            {
                menuBandejaArmado = false;
                if (timerMenuBandeja != null) timerMenuBandeja.Stop();
            };
            menuAbrir = new ToolStripMenuItem(Loc.T("Abrir ventana", "Open window"));
            menuAbrir.Font = new Font(menuBandeja.Font, FontStyle.Bold);
            menuAbrir.Click += delegate { MostrarVentana(); };
            menuActivar = new ToolStripMenuItem(Loc.T("Activar sonidos", "Enable sounds"));
            menuActivar.Click += delegate { EstablecerActivado(!activado); };
            menuUnSonido = new ToolStripMenuItem(Loc.T("Un sonido para todo\u2026", "One sound for all\u2026"));
            menuUnSonido.Click += delegate { ElegirSonidoParaTodo(true); };
            menuInicio = new ToolStripMenuItem(Loc.T("Iniciar con Windows", "Start with Windows"));
            menuInicio.Click += delegate
            {
                chkInicio.Checked = !chkInicio.Checked;
                ActualizarUIEstado();
            };
            menuSalir = new ToolStripMenuItem(Loc.T("Salir", "Exit"));
            menuSalir.Click += delegate
            {
                salirDeVerdad = true;
                Close();
            };
            menuBandeja.Items.Add(menuAbrir);
            menuBandeja.Items.Add(menuActivar);
            menuBandeja.Items.Add(menuUnSonido);
            menuBandeja.Items.Add(menuInicio);
            menuBandeja.Items.Add(new ToolStripSeparator());
            menuBandeja.Items.Add(menuSalir);

            notifyIcon = new NotifyIcon();
            notifyIcon.Icon = Icon != null ? Icon : SystemIcons.Application;
            notifyIcon.Text = Loc.Titulo;
            notifyIcon.ContextMenuStrip = menuBandeja;
            notifyIcon.Visible = true;
            notifyIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) MostrarMenuBandeja();
            };
        }

        void PintarHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Rectangle r = pnlHeader.ClientRectangle;
            using (LinearGradientBrush br = new LinearGradientBrush(
                new Point(0, 0), new Point(r.Width, 0),
                Color.FromArgb(67, 56, 202), Color.FromArgb(109, 40, 217)))
            {
                g.FillRectangle(br, r);
            }
            using (SolidBrush deco = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
            {
                g.FillEllipse(deco, 520, -55, 150, 150);
                g.FillEllipse(deco, 468, 42, 86, 86);
            }
            using (SolidBrush deco2 = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
            {
                g.FillEllipse(deco2, 570, 40, 56, 56);
            }
            using (Font fTitulo = new Font("Segoe UI", 19f, FontStyle.Bold))
            using (SolidBrush bTitulo = new SolidBrush(Color.White))
            {
                g.DrawString(Loc.Titulo, fTitulo, bTitulo, 22, 12);
            }
            using (Font fSub = new Font("Segoe UI", 9.5f, FontStyle.Regular))
            using (SolidBrush bSub = new SolidBrush(Color.FromArgb(224, 231, 255)))
            {
                g.DrawString(Loc.T("Tu rat\u00F3n y tu teclado, con los sonidos que t\u00FA elijas",
                                   "Your mouse and keyboard, with the sounds you choose"),
                             fSub, bSub, 25, 51);
            }
        }

        void PintarToolbar(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            using (Pen linea = new Pen(BordeSuave))
                g.DrawLine(linea, 0, pnlToolbar.Height - 1, pnlToolbar.Width, pnlToolbar.Height - 1);
            Color c = activado ? Color.FromArgb(34, 197, 94) : Color.FromArgb(148, 163, 184);
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(46, c.R, c.G, c.B)))
                g.FillEllipse(halo, 24, 22, 18, 18);
            using (SolidBrush b = new SolidBrush(c))
                g.FillEllipse(b, 28, 26, 10, 10);
        }

        void ActualizarUIEstado()
        {
            if (interruptorGlobal != null) interruptorGlobal.Establecer(activado);
            if (lblActivar != null) lblActivar.Text = Loc.T("Activar", "Enable");
            if (menuActivar != null) menuActivar.Checked = activado;
            if (menuInicio != null && chkInicio != null) menuInicio.Checked = chkInicio.Checked;
            lblEstado.Text = activado
                ? Loc.T("Sonidos activados", "Sounds on")
                : Loc.T("Sonidos desactivados", "Sounds off");
            ActualizarSubtitulo();
            pnlToolbar.Invalidate();
        }

        void ActualizarSubtitulo()
        {
            if (aviso != null)
            {
                lblEstadoSub.Text = aviso;
                lblEstadoSub.ForeColor = avisoColor;
                return;
            }
            lblEstadoSub.ForeColor = TextoSecundario;
            lblEstadoSub.Text = activado
                ? Loc.T("Escuchando rat\u00F3n y teclado", "Listening to mouse and keyboard")
                : Loc.T("No se reproducir\u00E1 ning\u00FAn sonido", "No sounds will play");
        }

        void MostrarAviso(string texto)
        {
            MostrarMensaje(texto, Color.FromArgb(220, 38, 38));
        }

        void MostrarExito(string texto)
        {
            MostrarMensaje(texto, Color.FromArgb(21, 128, 61));
        }

        void MostrarMensaje(string texto, Color color)
        {
            if (IsDisposed) return;
            aviso = texto;
            avisoColor = color;
            timerAviso.Stop();
            timerAviso.Start();
            ActualizarSubtitulo();
        }

        // ------------------------------------------------------------- acciones
        void EstablecerActivado(bool nuevo)
        {
            if (nuevo == activado)
            {
                ActualizarUIEstado();
                return;
            }
            activado = nuevo;
            if (activado) InstalarHooks();
            else DesinstalarHooks();
            ActualizarUIEstado();
            GuardarConfig();
            Log.Escribir("activado=" + activado);
        }

        void CambiarIdioma(string idioma)
        {
            if (idioma != "en") idioma = "es";
            if (Loc.Idioma == idioma) return;
            Loc.Idioma = idioma;
            AplicarIdioma();
            GuardarConfig();
            Log.Escribir("idioma=" + idioma);
        }

        void AplicarVolumen(int valor, bool guardar)
        {
            volumen = valor;
            AudioEngine.Volumen = valor;
            if (lblVolumenPct != null)
            {
                lblVolumenPct.Text = valor + "%";
                lblVolumenPct.ForeColor = valor > 100 ? Color.FromArgb(217, 119, 6) : Acento;
            }
            if (guardar)
            {
                GuardarConfig();
                Log.Escribir("volumen=" + valor);
            }
        }

        void AplicarIdioma()
        {
            Text = Loc.Titulo;
            lblIdioma.Text = Loc.T("Idioma", "Language");
            lblIdioma.Location = new Point(508 - lblIdioma.Width, 17);
            if (lblVolumen != null)
            {
                lblVolumen.Text = Loc.T("Volumen", "Volume");
                lblVolumen.Location = new Point(344 - lblVolumen.Width, 19);
                sliderVolumen.AccessibleName = Loc.T("Volumen", "Volume");
                tooltip.SetToolTip(sliderVolumen, Loc.T(
                    "Volumen del sonido. Arrastra hasta 200 % para subirlo m\u00E1s.",
                    "Sound volume. Drag up to 200% to make it louder."));
            }
            foreach (Evento ev in eventos) ev.Nombre = Loc.NombreEvento(ev.Id);
            lblSeccion.Text = Loc.T("\u00BFQU\u00C9 DEBE SONAR?", "WHAT SHOULD PLAY?");
            chkInicio.Text = Loc.T("Iniciar con Windows", "Start with Windows");
            lblPie.Text = Loc.T("Arrastra un audio a una fila  \u00B7  WAV, MP3, WMA, M4A, FLAC u OGG",
                                "Drag audio onto a row  \u00B7  WAV, MP3, WMA, M4A, FLAC or OGG");
            lblPie.Location = new Point(616 - lblPie.Width, 603);
            btnUnSonido.Text = Loc.T("Un sonido para todo", "One sound for all");
            tooltip.SetToolTip(btnUnSonido, Loc.T("Elegir un sonido y aplicarlo a todos los botones del rat\u00F3n",
                                                 "Choose one sound and apply it to every mouse button"));
            foreach (FilaEvento fila in filas.Values) fila.AplicarIdioma();
            if (filaTeclas != null) filaTeclas.AplicarIdioma();
            if (menuAbrir != null)
            {
                menuAbrir.Text = Loc.T("Abrir ventana", "Open window");
                menuActivar.Text = Loc.T("Activar sonidos", "Enable sounds");
                menuUnSonido.Text = Loc.T("Un sonido para todo\u2026", "One sound for all\u2026");
                menuInicio.Text = Loc.T("Iniciar con Windows", "Start with Windows");
                menuSalir.Text = Loc.T("Salir", "Exit");
                notifyIcon.Text = Loc.Titulo;
                tooltip.SetToolTip(cboIdioma, Loc.T("Cambiar el idioma de la aplicaci\u00F3n", "Change the application language"));
            }
            ActualizarUIEstado();
            pnlHeader.Invalidate();
        }

        void MostrarVentana()
        {
            if (IsDisposed) return;
            cursorSobreProbar = false;
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (notifyIcon != null) notifyIcon.Visible = true;
            Log.Escribir("Ventana mostrada");
        }

        void MostrarMenuBandeja()
        {
            if (menuBandeja == null) return;
            ActualizarUIEstado();
            Log.Escribir("menu de bandeja solicitado");
            Point pos = Cursor.Position;
            int alto = menuBandeja.GetPreferredSize(Size.Empty).Height;
            int y = pos.Y - alto - 6;
            if (y < 0) y = pos.Y + 6;

            // El menu debe tener el foco para cerrarse al hacer clic fuera.
            // Se usa la ventana interna del NotifyIcon, igual que el menu del clic derecho.
            IntPtr hBandeja = ObtenerHandleBandeja();
            bool foco = false;
            if (hBandeja != IntPtr.Zero) foco = Nativo.SetForegroundWindow(hBandeja);
            menuBandejaArmado = false;
            menuBandeja.Show(new Point(pos.X, y));
            if (!foco) Nativo.SetForegroundWindow(menuBandeja.Handle);
            Nativo.PostMessage(hBandeja != IntPtr.Zero ? hBandeja : menuBandeja.Handle,
                               0x0000, IntPtr.Zero, IntPtr.Zero);
            if (timerMenuBandeja != null) timerMenuBandeja.Start();
        }

        void VigilarMenuBandeja()
        {
            if (menuBandeja == null || !menuBandeja.Visible)
            {
                if (timerMenuBandeja != null) timerMenuBandeja.Stop();
                return;
            }
            bool pulsado = Nativo.HayBotonRatonPresionado();
            if (!menuBandejaArmado)
            {
                if (!pulsado) menuBandejaArmado = true;
                return;
            }
            if (!pulsado) return;
            if (menuBandeja.Bounds.Contains(Cursor.Position)) return;
            if (timerMenuBandeja != null) timerMenuBandeja.Stop();
            Log.Escribir("menu de bandeja cerrado por clic fuera");
            menuBandeja.Close(ToolStripDropDownCloseReason.AppClicked);
        }

        IntPtr ObtenerHandleBandeja()
        {
            try
            {
                System.Reflection.FieldInfo campo = typeof(NotifyIcon).GetField(
                    "window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (campo == null) return IntPtr.Zero;
                object ventana = campo.GetValue(notifyIcon);
                if (ventana == null) return IntPtr.Zero;
                System.Reflection.PropertyInfo propiedad = ventana.GetType().GetProperty("Handle");
                if (propiedad == null) return IntPtr.Zero;
                return (IntPtr)propiedad.GetValue(ventana, null);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        void IniciarEscuchaInstancia()
        {
            if (eventoInstancia == null || hiloInstancia != null) return;
            hiloInstancia = new System.Threading.Thread(delegate()
            {
                while (!IsDisposed)
                {
                    try
                    {
                        if (!eventoInstancia.WaitOne(500)) continue;
                        if (IsDisposed) return;
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate { MostrarVentana(); });
                        }
                        catch
                        {
                            return;
                        }
                    }
                    catch
                    {
                        return;
                    }
                }
            });
            hiloInstancia.IsBackground = true;
            hiloInstancia.Name = "MostrarInstancia";
            hiloInstancia.Start();
        }

        void OcultarEnBandeja(bool avisar)
        {
            cursorSobreProbar = false;
            GuardarConfig();
            Hide();
            if (avisar && !avisoBandejaMostrado && notifyIcon != null)
            {
                avisoBandejaMostrado = true;
                notifyIcon.ShowBalloonTip(3000, Loc.Titulo,
                    Loc.T("La aplicaci\u00F3n sigue ejecut\u00E1ndose en la bandeja del sistema.",
                          "The app is still running in the notification area."),
                    ToolTipIcon.Info);
            }
            Log.Escribir("Ventana oculta en bandeja");
        }

        public void CursorSobreProbar(bool dentro)
        {
            cursorSobreProbar = dentro;
        }

        public bool EsAudio(string ruta)
        {
            try
            {
                if (string.IsNullOrEmpty(ruta) || !File.Exists(ruta)) return false;
                string ext = Path.GetExtension(ruta).ToLowerInvariant();
                return Array.IndexOf(ExtensionesAudio, ext) >= 0;
            }
            catch { return false; }
        }

        string FiltroAudio()
        {
            return Loc.T(
                "Archivos de audio (*.wav;*.mp3;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.opus)|*.wav;*.mp3;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.opus|Todos los archivos (*.*)|*.*",
                "Audio files (*.wav;*.mp3;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.opus)|*.wav;*.mp3;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.opus|All files (*.*)|*.*");
        }

        public string ElegirArchivoAudio(IWin32Window propietario, string rutaActual, string titulo)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = titulo;
                dlg.Filter = FiltroAudio();
                dlg.CheckFileExists = true;
                try
                {
                    string actual = ResolverRuta(rutaActual);
                    if (actual != null)
                    {
                        dlg.InitialDirectory = Path.GetDirectoryName(actual);
                        dlg.FileName = Path.GetFileName(actual);
                    }
                }
                catch { }
                DialogResult r = propietario != null ? dlg.ShowDialog(propietario) : dlg.ShowDialog();
                if (r == DialogResult.OK) return dlg.FileName;
                return null;
            }
        }

        public void ElegirSonido(Evento ev)
        {
            string archivo = ElegirArchivoAudio(this, ev.Ruta,
                Loc.T("Elegir sonido para: ", "Choose a sound for: ") + ev.Nombre);
            if (archivo != null) AsignarSonido(ev, archivo);
        }

        void ElegirSonidoParaTodo()
        {
            ElegirSonidoParaTodo(false);
        }

        void ElegirSonidoParaTodo(bool desdeBandeja)
        {
            string archivo = ElegirArchivoAudio(this, null,
                Loc.T("Elegir un sonido para todos los botones del rat\u00F3n", "Choose one sound for every mouse button"));
            if (archivo != null) AplicarSonidoATodos(archivo, desdeBandeja);
        }

        void AplicarSonidoATodos(string archivo)
        {
            AplicarSonidoATodos(archivo, false);
        }

        void AplicarSonidoATodos(string archivo, bool avisarBandeja)
        {
            try
            {
                if (string.IsNullOrEmpty(archivo) || !File.Exists(archivo))
                {
                    MostrarAviso(Loc.T("El archivo seleccionado no existe", "The selected file does not exist"));
                    return;
                }
                string ext = Path.GetExtension(archivo).ToLowerInvariant();
                if (Array.IndexOf(ExtensionesAudio, ext) < 0)
                {
                    MessageBox.Show(this,
                        Loc.T("Ese formato de archivo no es compatible.\n\nUsa un archivo WAV, MP3, WMA, M4A/AAC, FLAC u OGG.",
                              "That file format is not supported.\n\nUse a WAV, MP3, WMA, M4A/AAC, FLAC or OGG file."),
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string full = Path.GetFullPath(archivo);
                try
                {
                    AudioEngine.Reproducir(full);
                }
                catch (Exception ex)
                {
                    Log.Escribir("No se pudo previsualizar " + full + ": " + ex.Message);
                    MessageBox.Show(this,
                        Loc.T("No se pudo reproducir ese archivo de audio.\n\n", "That audio file could not be played.\n\n") + ex.Message,
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                string ruta = Relativizar(full);
                foreach (Evento ev in eventos)
                {
                    ev.Ruta = ruta;
                    ev.Activo = true;
                    FilaEvento fila;
                    if (filas.TryGetValue(ev.Id, out fila)) fila.ActualizarVista();
                }
                GuardarConfig();
                Log.Escribir("Sonido aplicado a todos los botones del raton -> " + ruta);
                MostrarExito(Loc.T("Sonido aplicado a todos los botones del rat\u00F3n", "Sound applied to every mouse button"));
                if (avisarBandeja && notifyIcon != null)
                {
                    notifyIcon.ShowBalloonTip(3000, Loc.Titulo,
                        Loc.T("Sonido aplicado a todos los botones del rat\u00F3n", "Sound applied to every mouse button"),
                        ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                Log.Escribir("Error aplicando sonido a todas las acciones: " + ex.Message);
                MostrarAviso(Loc.T("No se pudo aplicar el sonido", "The sound could not be applied"));
                if (avisarBandeja && notifyIcon != null)
                {
                    notifyIcon.ShowBalloonTip(3000, Loc.Titulo,
                        Loc.T("No se pudo aplicar el sonido", "The sound could not be applied"),
                        ToolTipIcon.Warning);
                }
            }
        }

        public void AsignarSonido(Evento ev, string archivo)
        {
            try
            {
                if (string.IsNullOrEmpty(archivo) || !File.Exists(archivo))
                {
                    MostrarAviso(Loc.T("El archivo seleccionado no existe", "The selected file does not exist"));
                    return;
                }
                string ext = Path.GetExtension(archivo).ToLowerInvariant();
                if (Array.IndexOf(ExtensionesAudio, ext) < 0)
                {
                    MessageBox.Show(this,
                        Loc.T("Ese formato de archivo no es compatible.\n\nUsa un archivo WAV, MP3, WMA, M4A/AAC, FLAC u OGG.",
                              "That file format is not supported.\n\nUse a WAV, MP3, WMA, M4A/AAC, FLAC or OGG file."),
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string full = Path.GetFullPath(archivo);

                // Probar primero: los WAV dañados fallan de inmediato
                try
                {
                    AudioEngine.Reproducir(full);
                }
                catch (Exception ex)
                {
                    Log.Escribir("No se pudo previsualizar " + full + ": " + ex.Message);
                    MessageBox.Show(this,
                        Loc.T("No se pudo reproducir ese archivo de audio.\n\n", "That audio file could not be played.\n\n") + ex.Message,
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                string rutaAnterior = ResolverRuta(ev.Ruta);
                if (rutaAnterior != null && !string.Equals(rutaAnterior, full, StringComparison.OrdinalIgnoreCase))
                    AudioEngine.Liberar(rutaAnterior);

                ev.Ruta = Relativizar(full);
                ev.Activo = true;
                FilaEvento fila;
                if (filas.TryGetValue(ev.Id, out fila)) fila.ActualizarVista();
                GuardarConfig();
                Log.Escribir("Sonido asignado " + ev.Id + " -> " + ev.Ruta);
            }
            catch (Exception ex)
            {
                Log.Escribir("Error asignando sonido: " + ex.Message);
                MostrarAviso(Loc.T("No se pudo asignar el sonido", "The sound could not be assigned"));
            }
        }

        public void ProbarEvento(Evento ev)
        {
            string ruta = ResolverRuta(ev.Ruta);
            if (ruta == null)
            {
                MostrarAviso(Loc.T("No se encuentra el archivo: ", "File not found: ") + Path.GetFileName(ev.Ruta));
                return;
            }
            try
            {
                AudioEngine.Reproducir(ruta);
            }
            catch (Exception ex)
            {
                Log.Escribir("Error al probar: " + ex.Message);
                MostrarAviso(Loc.T("No se pudo reproducir ese sonido", "That sound could not be played"));
            }
        }

        // ---------------------------------------------------- sonidos por tecla
        public bool CapturandoTecla
        {
            get { return capturandoTecla; }
            set { capturandoTecla = value; }
        }

        public void AbrirTeclas()
        {
            if (dialogoTeclasAbierto) return;
            dialogoTeclasAbierto = true;
            pausarTeclado = true;
            try
            {
                using (DialogoTeclas dlg = new DialogoTeclas(this))
                {
                    dlg.ShowDialog(this);
                }
            }
            finally
            {
                pausarTeclado = false;
                dialogoTeclasAbierto = false;
                if (filaTeclas != null) filaTeclas.ActualizarVista();
            }
        }

        public Dictionary<int, string> ObtenerTeclas()
        {
            return new Dictionary<int, string>(teclasPorVk);
        }

        public string RutaDeTecla(int vk)
        {
            string ruta;
            if (teclasPorVk.TryGetValue(Teclas.Normalizar(vk), out ruta)) return ruta;
            return null;
        }

        public bool ValidarYProbarAudio(string archivo, out string rutaRelativa, out string error)
        {
            rutaRelativa = null;
            error = null;
            if (string.IsNullOrEmpty(archivo) || !File.Exists(archivo))
            {
                error = Loc.T("El archivo seleccionado no existe", "The selected file does not exist");
                return false;
            }
            string ext = Path.GetExtension(archivo).ToLowerInvariant();
            if (Array.IndexOf(ExtensionesAudio, ext) < 0)
            {
                error = Loc.T("Ese formato de archivo no es compatible.\n\nUsa un archivo WAV, MP3, WMA, M4A/AAC, FLAC u OGG.",
                              "That file format is not supported.\n\nUse a WAV, MP3, WMA, M4A/AAC, FLAC or OGG file.");
                return false;
            }
            string full = Path.GetFullPath(archivo);
            try
            {
                AudioEngine.Reproducir(full);
            }
            catch (Exception ex)
            {
                Log.Escribir("No se pudo previsualizar " + full + ": " + ex.Message);
                error = Loc.T("No se pudo reproducir ese archivo de audio.\n\n", "That audio file could not be played.\n\n") + ex.Message;
                return false;
            }
            rutaRelativa = Relativizar(full);
            return true;
        }

        public bool AsignarSonidoATecla(int vk, string archivo, out string error)
        {
            error = null;
            int n = Teclas.Normalizar(vk);
            if (!Teclas.EsValida(n))
            {
                error = Loc.T("Esa tecla no se puede asignar", "That key cannot be assigned");
                return false;
            }
            string rutaRelativa;
            if (!ValidarYProbarAudio(archivo, out rutaRelativa, out error)) return false;
            string anterior;
            if (teclasPorVk.TryGetValue(n, out anterior))
            {
                string rutaAnterior = ResolverRuta(anterior);
                string rutaNueva = ResolverRuta(rutaRelativa);
                if (rutaAnterior != null && !string.Equals(rutaAnterior, rutaNueva, StringComparison.OrdinalIgnoreCase))
                    AudioEngine.Liberar(rutaAnterior);
            }
            teclasPorVk[n] = rutaRelativa;
            GuardarConfig();
            Log.Escribir("Sonido de tecla asignado vk=" + n + " (" + Teclas.Nombre(n) + ") -> " + rutaRelativa);
            MostrarExito(Loc.T("Sonido de tecla guardado", "Key sound saved"));
            return true;
        }

        public bool HaySonidoDeTeclado
        {
            get { return teclasPorVk.Count > 0; }
        }

        public void QuitarSonidoDeTodoElTeclado()
        {
            HashSet<string> liberar = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, string> par in teclasPorVk)
            {
                string r = ResolverRuta(par.Value);
                if (r != null) liberar.Add(r);
            }
            teclasPorVk.Clear();
            foreach (string r in liberar) AudioEngine.Liberar(r);
            GuardarConfig();
            if (filaTeclas != null) filaTeclas.ActualizarVista();
            Log.Escribir("Sonido quitado de todo el teclado");
            MostrarExito(Loc.T("Teclado sin sonido", "Keyboard muted"));
        }

        public bool AplicarSonidoATodoElTeclado(string archivo, List<int> claves, out string error)
        {
            error = null;
            string rutaRelativa;
            if (!ValidarYProbarAudio(archivo, out rutaRelativa, out error)) return false;
            string rutaNueva = ResolverRuta(rutaRelativa);
            HashSet<string> liberar = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, string> par in teclasPorVk)
            {
                string r = ResolverRuta(par.Value);
                if (r != null) liberar.Add(r);
            }
            teclasPorVk.Clear();
            if (claves != null)
            {
                foreach (int vk in claves)
                {
                    int n = Teclas.Normalizar(vk);
                    if (Teclas.EsValida(n)) teclasPorVk[n] = rutaRelativa;
                }
            }
            if (rutaNueva != null) liberar.Remove(rutaNueva);
            foreach (string r in liberar) AudioEngine.Liberar(r);
            GuardarConfig();
            if (filaTeclas != null) filaTeclas.ActualizarVista();
            Log.Escribir("Sonido aplicado a todas las teclas -> " + rutaRelativa + " (" + teclasPorVk.Count + " teclas)");
            MostrarExito(Loc.T("Todo el teclado usa el mismo sonido", "Every key uses the same sound"));
            return true;
        }

        public bool ProbarSonidoDeTecla(int vk, out string error)
        {
            error = null;
            string rutaTecla = RutaDeTecla(Teclas.Normalizar(vk));
            if (rutaTecla == null)
            {
                error = Loc.T("Esta tecla no tiene sonido propio", "This key has no custom sound");
                return false;
            }
            if (rutaTecla.Length == 0)
            {
                error = Loc.T("Esta tecla está silenciada", "This key is muted");
                return false;
            }
            string ruta = ResolverRuta(rutaTecla);
            if (ruta == null)
            {
                error = Loc.T("No se encuentra el archivo de esta tecla", "The sound file for this key was not found");
                return false;
            }
            try
            {
                AudioEngine.Reproducir(ruta);
                return true;
            }
            catch (Exception ex)
            {
                Log.Escribir("Error al probar tecla: " + ex.Message);
                error = Loc.T("No se pudo reproducir ese sonido", "That sound could not be played");
                return false;
            }
        }

        public void QuitarSonidoDeTecla(int vk)
        {
            int n = Teclas.Normalizar(vk);
            string anterior;
            if (!teclasPorVk.TryGetValue(n, out anterior)) return;
            bool silenciada = string.IsNullOrEmpty(anterior);
            teclasPorVk.Remove(n);
            string ruta = ResolverRuta(anterior);
            if (ruta != null) AudioEngine.Liberar(ruta);
            GuardarConfig();
            if (silenciada)
            {
                Log.Escribir("Silencio de tecla quitado vk=" + n);
                MostrarExito(Loc.T("La tecla queda sin sonido", "Key is now silent"));
            }
            else
            {
                Log.Escribir("Sonido de tecla quitado vk=" + n);
                MostrarExito(Loc.T("Sonido de tecla quitado", "Key sound removed"));
            }
        }

        public void SilenciarTecla(int vk)
        {
            int n = Teclas.Normalizar(vk);
            if (!Teclas.EsValida(n)) return;
            string anterior;
            if (teclasPorVk.TryGetValue(n, out anterior))
            {
                if (string.IsNullOrEmpty(anterior)) return;
                string ruta = ResolverRuta(anterior);
                if (ruta != null) AudioEngine.Liberar(ruta);
            }
            teclasPorVk[n] = "";
            GuardarConfig();
            Log.Escribir("Tecla silenciada vk=" + n + " (" + Teclas.Nombre(n) + ")");
            MostrarExito(Loc.T("Tecla silenciada", "Key muted"));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Nativo.WM_MOSTRAR_APP)
            {
                MostrarVentana();
                return;
            }
            base.WndProc(ref m);
        }

        // --------------------------------------------------------------- hooks
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            IniciarEscuchaInstancia();
            if (activado)
            {
                InstalarHooks();
                ActualizarUIEstado();
            }
            if (arrancarMinimizado) OcultarEnBandeja(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!salirDeVerdad &&
                (e.CloseReason == CloseReason.UserClosing ||
                 e.CloseReason == CloseReason.None ||
                 e.CloseReason == CloseReason.TaskManagerClosing))
            {
                e.Cancel = true;
                OcultarEnBandeja(true);
                return;
            }
            DesinstalarHooks();
            AudioEngine.Cerrar();
            GuardarConfig();
            if (notifyIcon != null)
            {
                notifyIcon.Visible = false;
                notifyIcon.Dispose();
                notifyIcon = null;
            }
            Log.Escribir("Aplicacion cerrada");
        }

        void InstalarHooks()
        {
            if (hMouse != IntPtr.Zero || hTeclado != IntPtr.Zero) return;
            teclasPulsadas.Clear();
            mouseProc = MouseHook;
            tecladoProc = TecladoHook;
            IntPtr modulo = Nativo.GetModuleHandle(null);
            hMouse = Nativo.SetWindowsHookEx(Nativo.WH_MOUSE_LL, mouseProc, modulo, 0);
            hTeclado = Nativo.SetWindowsHookEx(Nativo.WH_KEYBOARD_LL, tecladoProc, modulo, 0);
            if (hMouse == IntPtr.Zero || hTeclado == IntPtr.Zero)
            {
                int codigo = Marshal.GetLastWin32Error();
                DesinstalarHooks();
                activado = false;
                Log.Escribir("Fallo al instalar hooks, codigo=" + codigo);
                MessageBox.Show(this,
                    Loc.T("No se pudieron activar los sonidos (error " + codigo + ").",
                          "The sounds could not be enabled (error " + codigo + ")."),
                    Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Log.Escribir("Hooks instalados");
        }

        void DesinstalarHooks()
        {
            if (hMouse != IntPtr.Zero)
            {
                Nativo.UnhookWindowsHookEx(hMouse);
                hMouse = IntPtr.Zero;
            }
            if (hTeclado != IntPtr.Zero)
            {
                Nativo.UnhookWindowsHookEx(hTeclado);
                hTeclado = IntPtr.Zero;
            }
            mouseProc = null;
            tecladoProc = null;
            teclasPulsadas.Clear();
        }

        IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    int msg = wParam.ToInt32();
                    Nativo.MSLLHOOKSTRUCT info = (Nativo.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Nativo.MSLLHOOKSTRUCT));
                    bool inyectado = (info.flags & 0x01) != 0;
                    string id = null;
                    switch (msg)
                    {
                        case Nativo.WM_LBUTTONDOWN:
                        case Nativo.WM_LBUTTONDBLCLK:
                            id = "clic_izquierdo";
                            break;
                        case Nativo.WM_RBUTTONDOWN:
                        case Nativo.WM_RBUTTONDBLCLK:
                            id = "clic_derecho";
                            break;
                        case Nativo.WM_MBUTTONDOWN:
                        case Nativo.WM_MBUTTONDBLCLK:
                            id = "clic_medio";
                            break;
                        case Nativo.WM_MOUSEWHEEL:
                            {
                                short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                                if (delta > 0) id = "rueda_arriba";
                                else if (delta < 0) id = "rueda_abajo";
                                break;
                            }
                    }
                    if (id == "clic_izquierdo" && cursorSobreProbar)
                        return Nativo.CallNextHookEx(hMouse, nCode, wParam, lParam);
                    if (id != null && EsVentanaPropia(info.pt))
                        return Nativo.CallNextHookEx(hMouse, nCode, wParam, lParam);
                    if (id != null) Disparar(id, inyectado);
                }
                catch (Exception ex)
                {
                    Log.Escribir("Error hook raton: " + ex.Message);
                }
            }
            return Nativo.CallNextHookEx(hMouse, nCode, wParam, lParam);
        }

        bool EsVentanaPropia(Nativo.POINT p)
        {
            try
            {
                IntPtr h = Nativo.WindowFromPoint(p);
                if (h == IntPtr.Zero) return false;
                IntPtr raiz = Nativo.GetAncestor(h, Nativo.GA_ROOT);
                if (raiz == IntPtr.Zero) raiz = h;
                uint pid;
                Nativo.GetWindowThreadProcessId(raiz, out pid);
                return pid == IdProceso;
            }
            catch { return false; }
        }

        IntPtr TecladoHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    if (capturandoTecla)
                        return Nativo.CallNextHookEx(hTeclado, nCode, wParam, lParam);
                    int msg = wParam.ToInt32();
                    if (msg == Nativo.WM_KEYDOWN || msg == Nativo.WM_SYSKEYDOWN ||
                        msg == Nativo.WM_KEYUP || msg == Nativo.WM_SYSKEYUP)
                    {
                        Nativo.KBDLLHOOKSTRUCT kb = (Nativo.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Nativo.KBDLLHOOKSTRUCT));
                        int vk = Teclas.VkFisico((int)kb.vkCode, (int)kb.scanCode, kb.flags);
                        bool inyectado = (kb.flags & 0x10) != 0;
                        bool abajo = (msg == Nativo.WM_KEYDOWN || msg == Nativo.WM_SYSKEYDOWN);
                        if (abajo)
                        {
                            if (teclasPulsadas.Add(vk) && !pausarTeclado)
                                DispararTecla(vk, inyectado);
                        }
                        else
                        {
                            teclasPulsadas.Remove(vk);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Escribir("Error hook teclado: " + ex.Message);
                }
            }
            return Nativo.CallNextHookEx(hTeclado, nCode, wParam, lParam);
        }

        void DispararTecla(int vk, bool inyectado)
        {
            int n = Teclas.Normalizar(vk);
            string rutaTecla;
            if (!teclasPorVk.TryGetValue(n, out rutaTecla)) return;
            try
            {
                if (!activado) return;
                if (rutaTecla.Length == 0)
                {
                    Log.Escribir("trigger tecla " + n + " (" + Teclas.Nombre(n) + ")" +
                                 (inyectado ? " [inyectado]" : " [real]") + " (silenciada)");
                    return;
                }
                string ruta = ResolverRuta(rutaTecla);
                if (ruta == null)
                {
                    Log.Escribir("trigger tecla " + n + " (" + Teclas.Nombre(n) + ")" +
                                 (inyectado ? " [inyectado]" : " [real]") + " (archivo no encontrado)");
                    return;
                }
                Log.Escribir("trigger tecla " + n + " (" + Teclas.Nombre(n) + ")" +
                             (inyectado ? " [inyectado]" : " [real]") + " -> " + Path.GetFileName(ruta));
                AudioEngine.Reproducir(ruta);
            }
            catch (Exception ex)
            {
                Log.Escribir("Error audio en tecla " + n + ": " + ex.Message);
                MostrarAviso(Loc.T("No se pudo reproducir el sonido", "The sound could not be played"));
            }
        }

        void Disparar(string id, bool inyectado)
        {
            try
            {
                if (!activado) return;
                Evento ev;
                if (!porId.TryGetValue(id, out ev)) return;
                if (!ev.Activo) return;
                string ruta = ResolverRuta(ev.Ruta);
                if (ruta == null)
                {
                    Log.Escribir("trigger " + id + (inyectado ? " [inyectado]" : " [real]") + " (archivo no encontrado)");
                    return;
                }
                Log.Escribir("trigger " + id + (inyectado ? " [inyectado]" : " [real]") + " -> " + Path.GetFileName(ruta));
                AudioEngine.Reproducir(ruta);
            }
            catch (Exception ex)
            {
                Log.Escribir("Error audio en " + id + ": " + ex.Message);
                MostrarAviso(Loc.T("No se pudo reproducir el sonido", "The sound could not be played"));
            }
        }

        // ---------------------------------------------------- inicio con Windows
        bool EstaEnInicio()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY, false))
                {
                    if (k == null) return false;
                    object valor = k.GetValue(RUN_VALOR);
                    if (valor == null) return false;
                    string esperado = "\"" + Application.ExecutablePath + "\" --minimizado";
                    return string.Equals(valor.ToString(), esperado, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        void chkInicio_CheckedChanged(object sender, EventArgs e)
        {
            if (cargandoInicio) return;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY, true))
                {
                    if (k == null) throw new Exception("No se pudo abrir el registro.");
                    if (chkInicio.Checked)
                        k.SetValue(RUN_VALOR, "\"" + Application.ExecutablePath + "\" --minimizado");
                    else
                        k.DeleteValue(RUN_VALOR, false);
                }
                Log.Escribir("Inicio con Windows=" + chkInicio.Checked);
            }
            catch (Exception ex)
            {
                cargandoInicio = true;
                chkInicio.Checked = !chkInicio.Checked;
                cargandoInicio = false;
                Log.Escribir("Error inicio con Windows: " + ex.Message);
                MostrarAviso(Loc.T("No se pudo cambiar el inicio con Windows", "Could not change the start with Windows setting"));
            }
        }
    }

    // --------------------------------------------------------- Dialogo teclas
    class TecladoVisual : Control
    {
        class TeclaDibujo
        {
            public int Vk;
            public string Texto;
            public float X, Y, Ancho, Alto;
            public Rectangle Rect;
        }

        const float UNIDADES_ANCHO = 23f;
        const float UNIDADES_ALTO = 6f;
        const float MARGEN = 14f;
        const int SEPARACION = 3;

        readonly List<TeclaDibujo> teclas = new List<TeclaDibujo>();
        readonly HashSet<int> asignadas = new HashSet<int>();
        readonly HashSet<int> silenciadas = new HashSet<int>();
        readonly Font fuente;
        int seleccionada = 0;
        TeclaDibujo sobre;

        public event Action<int> TeclaPulsada;

        public TecladoVisual()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(241, 245, 249);
            TabStop = false;
            fuente = new Font("Segoe UI", 7.5f, FontStyle.Bold);
            ConstruirTeclas();
        }

        public void EstablecerEstado(int vkSeleccionada, ICollection<int> vksAsignadas,
                                     ICollection<int> vksSilenciadas)
        {
            seleccionada = vkSeleccionada;
            asignadas.Clear();
            if (vksAsignadas != null)
                foreach (int vk in vksAsignadas) asignadas.Add(vk);
            silenciadas.Clear();
            if (vksSilenciadas != null)
                foreach (int vk in vksSilenciadas) silenciadas.Add(vk);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) fuente.Dispose();
            base.Dispose(disposing);
        }

        void Agregar(int vk, string texto, float x, float y, float ancho, float alto)
        {
            TeclaDibujo k = new TeclaDibujo();
            k.Vk = vk;
            k.Texto = texto;
            k.X = x;
            k.Y = y;
            k.Ancho = ancho;
            k.Alto = alto;
            teclas.Add(k);
        }

        // Teclas de letras, numeros y signos: se parte del codigo fisico
        // (scancode) para que la posicion y el simbolo mostrados coincidan
        // con la distribucion de teclado activa en Windows.
        void AgregarScan(int scan, int vkRespaldo, string respaldo, float x, float y)
        {
            AgregarScan(scan, vkRespaldo, respaldo, x, y, 1f, 1f);
        }

        void AgregarScan(int scan, int vkRespaldo, string respaldo, float x, float y, float ancho, float alto)
        {
            int vk = Teclas.VkDeScan(scan, vkRespaldo);
            Agregar(vk, Teclas.EtiquetaDeVk(vk, respaldo), x, y, ancho, alto);
        }

        void AgregarFilaScan(int[] scans, int[] vksRespaldo, string[] textos, float x0, float y)
        {
            for (int i = 0; i < scans.Length; i++)
                AgregarScan(scans[i], vksRespaldo[i], textos[i], x0 + i, y);
        }

        void ConstruirTeclas()
        {
            // Fila de funcion + navegacion superior
            Agregar(0x1B, "Esc", 0f, 0f, 1f, 0.8f);
            for (int i = 0; i < 4; i++)
                Agregar(0x70 + i, "F" + (i + 1), 1.5f + i, 0f, 1f, 0.8f);
            for (int i = 0; i < 4; i++)
                Agregar(0x74 + i, "F" + (i + 5), 6f + i, 0f, 1f, 0.8f);
            for (int i = 0; i < 4; i++)
                Agregar(0x78 + i, "F" + (i + 9), 10.5f + i, 0f, 1f, 0.8f);
            Agregar(0x2C, "PrtSc", 15.5f, 0f, 1f, 0.8f);
            Agregar(0x91, "ScrLk", 16.5f, 0f, 1f, 0.8f);
            Agregar(0x13, "Pause", 17.5f, 0f, 1f, 0.8f);

            // Fila de numeros
            AgregarScan(0x29, 0xDC, "`", 0f, 1f);
            AgregarFilaScan(new int[] { 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B },
                            new int[] { 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30 },
                            new string[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" },
                            1f, 1f);
            AgregarScan(0x0C, 0xBD, "-", 11f, 1f);
            AgregarScan(0x0D, 0xBB, "=", 12f, 1f);
            Agregar(0x08, "Back", 13f, 1f, 2f, 1f);
            Agregar(0x2D, "Ins", 15.5f, 1f, 1f, 1f);
            Agregar(0x24, "Home", 16.5f, 1f, 1f, 1f);
            Agregar(0x21, "PgUp", 17.5f, 1f, 1f, 1f);
            Agregar(0x90, "Num", 19f, 1f, 1f, 1f);
            Agregar(0x6F, "/", 20f, 1f, 1f, 1f);
            Agregar(0x6A, "*", 21f, 1f, 1f, 1f);
            Agregar(0x6D, "-", 22f, 1f, 1f, 1f);

            // Fila QWERTY
            Agregar(0x09, "Tab", 0f, 2f, 1.5f, 1f);
            AgregarFilaScan(new int[] { 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19 },
                            new int[] { 0x51, 0x57, 0x45, 0x52, 0x54, 0x59, 0x55, 0x49, 0x4F, 0x50 },
                            new string[] { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P" },
                            1.5f, 2f);
            AgregarScan(0x1A, 0xBA, "[", 11.5f, 2f);
            AgregarScan(0x1B, 0xBB, "]", 12.5f, 2f);
            AgregarScan(0x2B, 0xDC, "\\", 13.5f, 2f, 1.5f, 1f);
            Agregar(0x2E, "Del", 15.5f, 2f, 1f, 1f);
            Agregar(0x23, "End", 16.5f, 2f, 1f, 1f);
            Agregar(0x22, "PgDn", 17.5f, 2f, 1f, 1f);
            Agregar(0x67, "7", 19f, 2f, 1f, 1f);
            Agregar(0x68, "8", 20f, 2f, 1f, 1f);
            Agregar(0x69, "9", 21f, 2f, 1f, 1f);
            Agregar(0x6B, "+", 22f, 2f, 1f, 2f);

            // Fila ASDF
            Agregar(0x14, "Caps", 0f, 3f, 1.75f, 1f);
            AgregarFilaScan(new int[] { 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26 },
                            new int[] { 0x41, 0x53, 0x44, 0x46, 0x47, 0x48, 0x4A, 0x4B, 0x4C },
                            new string[] { "A", "S", "D", "F", "G", "H", "J", "K", "L" },
                            1.75f, 3f);
            AgregarScan(0x27, 0xBA, ";", 10.75f, 3f);
            AgregarScan(0x28, 0xDE, "'", 11.75f, 3f);
            Agregar(0x0D, "Enter", 12.75f, 3f, 2.25f, 1f);
            Agregar(0x64, "4", 19f, 3f, 1f, 1f);
            Agregar(0x65, "5", 20f, 3f, 1f, 1f);
            Agregar(0x66, "6", 21f, 3f, 1f, 1f);

            // Fila ZXCV. Las distribuciones ISO (como la espanola) tienen una
            // tecla extra entre Mayus izquierdo y Z; se muestra si existe.
            int vkIso = Teclas.VkDeScan(0x56, 0);
            if (vkIso != 0)
            {
                Agregar(0xA0, "LShift", 0f, 4f, 1.25f, 1f);
                Agregar(vkIso, Teclas.EtiquetaDeVk(vkIso, "<"), 1.25f, 4f, 1f, 1f);
            }
            else
            {
                Agregar(0xA0, "LShift", 0f, 4f, 2.25f, 1f);
            }
            AgregarFilaScan(new int[] { 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32 },
                            new int[] { 0x5A, 0x58, 0x43, 0x56, 0x42, 0x4E, 0x4D },
                            new string[] { "Z", "X", "C", "V", "B", "N", "M" },
                            2.25f, 4f);
            AgregarScan(0x33, 0xBC, ",", 9.25f, 4f);
            AgregarScan(0x34, 0xBE, ".", 10.25f, 4f);
            AgregarScan(0x35, 0xBF, "/", 11.25f, 4f);
            Agregar(0xA1, "RShift", 12.25f, 4f, 2.75f, 1f);
            Agregar(0x26, "\u2191", 16.5f, 4f, 1f, 1f);
            Agregar(0x61, "1", 19f, 4f, 1f, 1f);
            Agregar(0x62, "2", 20f, 4f, 1f, 1f);
            Agregar(0x63, "3", 21f, 4f, 1f, 1f);
            Agregar(0x0D, "Enter", 22f, 4f, 1f, 2f);

            // Fila inferior
            Agregar(0xA2, "LCtrl", 0f, 5f, 1.25f, 1f);
            Agregar(0x5B, "LWin", 1.25f, 5f, 1.25f, 1f);
            Agregar(0xA4, "LAlt", 2.5f, 5f, 1.25f, 1f);
            Agregar(0x20, Loc.T("Espacio", "Space"), 3.75f, 5f, 6.25f, 1f);
            Agregar(0xA5, "RAlt", 10f, 5f, 1.25f, 1f);
            Agregar(0x5C, "RWin", 11.25f, 5f, 1.25f, 1f);
            Agregar(0x5D, "Menu", 12.5f, 5f, 1.25f, 1f);
            Agregar(0xA3, "RCtrl", 13.75f, 5f, 1.25f, 1f);
            Agregar(0x25, "\u2190", 15.5f, 5f, 1f, 1f);
            Agregar(0x28, "\u2193", 16.5f, 5f, 1f, 1f);
            Agregar(0x27, "\u2192", 17.5f, 5f, 1f, 1f);
            Agregar(0x60, "0", 19f, 5f, 2f, 1f);
            Agregar(0x6E, ".", 21f, 5f, 1f, 1f);
        }

        public List<int> ObtenerTodasLasTeclas()
        {
            HashSet<int> vistos = new HashSet<int>();
            List<int> resultado = new List<int>();
            foreach (TeclaDibujo k in teclas)
            {
                if (vistos.Add(k.Vk)) resultado.Add(k.Vk);
            }
            return resultado;
        }

        void Recalcular()
        {
            float u = Math.Min((Width - 2f * MARGEN) / UNIDADES_ANCHO,
                               (Height - 2f * MARGEN) / UNIDADES_ALTO);
            if (u <= 0f) return;
            float ox = (Width - UNIDADES_ANCHO * u) / 2f;
            float oy = (Height - UNIDADES_ALTO * u) / 2f;
            foreach (TeclaDibujo k in teclas)
            {
                int x = (int)Math.Round(ox + k.X * u);
                int y = (int)Math.Round(oy + k.Y * u);
                int der = (int)Math.Round(ox + (k.X + k.Ancho) * u) - SEPARACION;
                int abajo = (int)Math.Round(oy + (k.Y + k.Alto) * u) - SEPARACION;
                k.Rect = new Rectangle(x, y, Math.Max(1, der - x), Math.Max(1, abajo - y));
            }
        }

        TeclaDibujo TeclaEn(Point p)
        {
            Recalcular();
            for (int i = teclas.Count - 1; i >= 0; i--)
                if (teclas[i].Rect.Contains(p)) return teclas[i];
            return null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Recalcular();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            Rectangle tablero = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath forma = Dibujo.FormaRedondeada(tablero, 14))
            using (SolidBrush relleno = new SolidBrush(Color.FromArgb(30, 41, 59)))
                g.FillPath(relleno, forma);
            using (GraphicsPath forma = Dibujo.FormaRedondeada(tablero, 14))
            using (Pen borde = new Pen(Color.FromArgb(51, 65, 85), 1f))
                g.DrawPath(borde, forma);

            foreach (TeclaDibujo k in teclas)
            {
                bool asignada = asignadas.Contains(k.Vk);
                bool silenciada = silenciadas.Contains(k.Vk);
                bool seleccion = k.Vk == seleccionada;
                bool hover = k == sobre;
                Color fondo, borde, texto;
                float grosor = 1f;
                if (seleccion)
                {
                    fondo = asignada ? Color.FromArgb(22, 78, 52)
                         : silenciada ? Color.FromArgb(30, 41, 59)
                         : Color.FromArgb(69, 36, 42);
                    borde = Color.FromArgb(248, 113, 113);
                    texto = asignada ? Color.FromArgb(220, 252, 231)
                          : silenciada ? Color.FromArgb(100, 116, 139)
                          : Color.FromArgb(254, 226, 226);
                    grosor = 2f;
                }
                else if (asignada)
                {
                    fondo = hover ? Color.FromArgb(22, 101, 52) : Color.FromArgb(22, 78, 52);
                    borde = Color.FromArgb(34, 197, 94);
                    texto = Color.FromArgb(220, 252, 231);
                    grosor = 2f;
                }
                else if (silenciada)
                {
                    fondo = hover ? Color.FromArgb(51, 65, 85) : Color.FromArgb(30, 41, 59);
                    borde = hover ? Color.FromArgb(148, 163, 184) : Color.FromArgb(100, 116, 139);
                    texto = Color.FromArgb(100, 116, 139);
                }
                else
                {
                    fondo = hover ? Color.FromArgb(71, 85, 105) : Color.FromArgb(51, 65, 85);
                    borde = hover ? Color.FromArgb(148, 163, 184) : Color.FromArgb(71, 85, 105);
                    texto = Color.FromArgb(226, 232, 240);
                }

                Rectangle r = k.Rect;
                using (GraphicsPath forma = Dibujo.FormaRedondeada(r, 6))
                using (SolidBrush relleno = new SolidBrush(fondo))
                    g.FillPath(relleno, forma);
                using (GraphicsPath forma = Dibujo.FormaRedondeada(r, 6))
                using (Pen p = new Pen(borde, grosor))
                    g.DrawPath(p, forma);
                if (asignada && seleccion)
                {
                    using (SolidBrush punto = new SolidBrush(Color.FromArgb(34, 197, 94)))
                        g.FillEllipse(punto, r.Right - 8, r.Top + 5, 4, 4);
                }
                else if (silenciada)
                {
                    int cx = r.Right - 9;
                    int cy = r.Top + 7;
                    using (Pen p = new Pen(Color.FromArgb(248, 113, 113), 1.4f))
                    {
                        g.DrawLine(p, cx - 2, cy - 2, cx + 2, cy + 2);
                        g.DrawLine(p, cx - 2, cy + 2, cx + 2, cy - 2);
                    }
                }
                TextRenderer.DrawText(g, k.Texto, fuente, r, texto,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            TeclaDibujo t = TeclaEn(e.Location);
            if (t != sobre)
            {
                sobre = t;
                Cursor = t != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (sobre != null)
            {
                sobre = null;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            TeclaDibujo t = TeclaEn(e.Location);
            if (t == null) return;
            if (TeclaPulsada != null) TeclaPulsada(t.Vk);
        }
    }

    class DialogoTeclas : Form
    {
        readonly VentanaPrincipal ventana;
        readonly TecladoVisual teclado;
        readonly Label lblSelTitulo;
        readonly Label lblSelInfo;
        readonly Label lblEstado;
        readonly Button btnElegir;
        readonly Button btnProbar;
        readonly Button btnQuitar;
        readonly Button btnSinSonido;
        readonly Button btnTodoTeclado;
        readonly Button btnQuitarTeclado;
        readonly Button btnOtra;
        readonly Button btnCerrar;
        readonly ToolTip tip;
        int vkSeleccionado = 0;

        public DialogoTeclas(VentanaPrincipal ventana)
        {
            this.ventana = ventana;
            Text = Loc.T("Sonidos por tecla", "Sounds per key");
            ClientSize = new Size(900, 496);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9f);
            try { Icon = ventana.Icon; } catch { }

            tip = new ToolTip();
            tip.AutoPopDelay = 8000;
            tip.InitialDelay = 400;
            tip.ReshowDelay = 100;

            Label lblTitulo = new Label();
            lblTitulo.AutoSize = true;
            lblTitulo.Location = new Point(20, 16);
            lblTitulo.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            lblTitulo.ForeColor = Color.FromArgb(15, 23, 42);
            lblTitulo.Text = Loc.T("Sonidos por tecla", "Sounds per key");
            Controls.Add(lblTitulo);

            Label lblAyuda = new Label();
            lblAyuda.AutoSize = false;
            lblAyuda.Location = new Point(20, 43);
            lblAyuda.Size = new Size(860, 32);
            lblAyuda.Font = new Font("Segoe UI", 8.75f);
            lblAyuda.ForeColor = Color.FromArgb(100, 116, 139);
            lblAyuda.Text = Loc.T(
                "Haz clic en una tecla para cambiar su sonido. En verde, las que tienen sonido propio; en rojo, la seleccionada; con \u00D7, las silenciadas. Las dem\u00E1s quedan sin sonido.",
                "Click a key to change its sound. Green keys have a custom sound; red is the selected key; keys marked \u00D7 are silent. The other keys stay silent.");
            Controls.Add(lblAyuda);

            teclado = new TecladoVisual();
            teclado.Location = new Point(20, 80);
            teclado.Size = new Size(860, 246);
            teclado.AccessibleName = Loc.T("Teclado", "Keyboard");
            teclado.TeclaPulsada += delegate(int vk) { SeleccionarTecla(vk); };
            Controls.Add(teclado);

            lblSelTitulo = new Label();
            lblSelTitulo.AutoSize = false;
            lblSelTitulo.AutoEllipsis = true;
            lblSelTitulo.Location = new Point(22, 340);
            lblSelTitulo.Size = new Size(462, 22);
            lblSelTitulo.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            lblSelTitulo.ForeColor = Color.FromArgb(15, 23, 42);
            lblSelTitulo.TextAlign = ContentAlignment.MiddleLeft;
            lblSelTitulo.UseMnemonic = false;
            Controls.Add(lblSelTitulo);

            lblSelInfo = new Label();
            lblSelInfo.AutoSize = false;
            lblSelInfo.AutoEllipsis = true;
            lblSelInfo.Location = new Point(22, 364);
            lblSelInfo.Size = new Size(462, 20);
            lblSelInfo.Font = new Font("Segoe UI", 8.75f);
            lblSelInfo.ForeColor = Color.FromArgb(100, 116, 139);
            lblSelInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblSelInfo.UseMnemonic = false;
            Controls.Add(lblSelInfo);

            btnElegir = CrearBoton(Loc.T("Elegir sonido\u2026", "Choose sound\u2026"), 1);
            btnElegir.Location = new Point(492, 342);
            btnElegir.Size = new Size(126, 34);
            btnElegir.Click += delegate { ElegirParaSeleccionada(); };
            Controls.Add(btnElegir);
            tip.SetToolTip(btnElegir, Loc.T("Elegir el sonido propio de la tecla seleccionada",
                                            "Choose the selected key's own sound"));

            btnProbar = CrearBoton(Loc.T("Probar", "Test"), 2);
            btnProbar.Location = new Point(626, 342);
            btnProbar.Size = new Size(72, 34);
            btnProbar.Click += delegate { ProbarSeleccionada(); };
            Controls.Add(btnProbar);
            tip.SetToolTip(btnProbar, Loc.T("Escuchar el sonido propio de la tecla seleccionada",
                                            "Play the selected key's own sound"));

            btnQuitar = CrearBoton(Loc.T("Quitar", "Remove"), 3);
            btnQuitar.Location = new Point(706, 342);
            btnQuitar.Size = new Size(78, 34);
            btnQuitar.Click += delegate { QuitarSeleccionada(); };
            Controls.Add(btnQuitar);
            tip.SetToolTip(btnQuitar, Loc.T("Quitar el sonido propio de la tecla seleccionada (queda sin sonido)",
                                            "Remove the selected key's sound (the key becomes silent)"));

            btnSinSonido = CrearBoton(Loc.T("Sin sonido", "No sound"), 2);
            btnSinSonido.Location = new Point(792, 342);
            btnSinSonido.Size = new Size(88, 34);
            btnSinSonido.Click += delegate { SilenciarSeleccionada(); };
            Controls.Add(btnSinSonido);
            tip.SetToolTip(btnSinSonido, Loc.T("Dejar la tecla seleccionada sin ning\u00FAn sonido",
                                              "Give the selected key no sound at all"));

            lblEstado = new Label();
            lblEstado.AutoSize = false;
            lblEstado.AutoEllipsis = true;
            lblEstado.Location = new Point(22, 402);
            lblEstado.Size = new Size(640, 20);
            lblEstado.Font = new Font("Segoe UI", 8.5f);
            lblEstado.ForeColor = Color.FromArgb(100, 116, 139);
            lblEstado.TextAlign = ContentAlignment.MiddleLeft;
            lblEstado.UseMnemonic = false;
            Controls.Add(lblEstado);

            btnTodoTeclado = CrearBoton(Loc.T("Un sonido para todo el teclado\u2026", "One sound for the whole keyboard\u2026"), 1);
            btnTodoTeclado.Location = new Point(20, 438);
            btnTodoTeclado.Size = new Size(256, 36);
            btnTodoTeclado.Click += delegate { UnSonidoParaTodoElTeclado(); };
            Controls.Add(btnTodoTeclado);
            tip.SetToolTip(btnTodoTeclado, Loc.T("Quitar los sonidos por tecla y usar un solo sonido para todas las teclas",
                                                "Remove per-key sounds and use one sound for every key"));

            btnQuitarTeclado = CrearBoton(Loc.T("Quitar sonido del teclado\u2026", "Remove keyboard sound\u2026"), 3);
            btnQuitarTeclado.Location = new Point(288, 438);
            btnQuitarTeclado.Size = new Size(256, 36);
            btnQuitarTeclado.Click += delegate { QuitarSonidoDeTodoElTeclado(); };
            Controls.Add(btnQuitarTeclado);
            tip.SetToolTip(btnQuitarTeclado, Loc.T("Quitar todos los sonidos por tecla para que todo el teclado quede sin sonido",
                                                  "Remove every per-key sound so the whole keyboard is silent"));

            btnOtra = CrearBoton(Loc.T("Otra tecla\u2026", "Another key\u2026"), 2);
            btnOtra.Location = new Point(556, 438);
            btnOtra.Size = new Size(126, 36);
            btnOtra.Click += delegate { CapturarOtraTecla(); };
            Controls.Add(btnOtra);
            tip.SetToolTip(btnOtra, Loc.T("Capturar una tecla que no aparece en el teclado (multimedia, etc.)",
                                          "Capture a key that is not shown on the keyboard (media keys, etc.)"));

            btnCerrar = CrearBoton(Loc.T("Cerrar", "Close"), 2);
            btnCerrar.Location = new Point(780, 438);
            btnCerrar.Size = new Size(100, 36);
            btnCerrar.Click += delegate { Close(); };
            Controls.Add(btnCerrar);
            CancelButton = btnCerrar;

            ActualizarDetalle();
        }

        Button CrearBoton(string texto, int estilo)
        {
            Button b = new Button();
            b.Text = texto;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Segoe UI", 8.25f, FontStyle.Bold);
            b.UseVisualStyleBackColor = false;
            Color fondo, textoColor, hover, pulsado;
            switch (estilo)
            {
                case 0: // principal
                    fondo = Color.FromArgb(79, 70, 229);
                    textoColor = Color.White;
                    hover = Color.FromArgb(67, 56, 202);
                    pulsado = Color.FromArgb(55, 48, 163);
                    break;
                case 1: // indigo suave
                    fondo = Color.FromArgb(238, 242, 255);
                    textoColor = Color.FromArgb(67, 56, 202);
                    hover = Color.FromArgb(224, 231, 255);
                    pulsado = Color.FromArgb(199, 210, 254);
                    break;
                case 3: // rojo suave
                    fondo = Color.FromArgb(254, 242, 242);
                    textoColor = Color.FromArgb(185, 28, 28);
                    hover = Color.FromArgb(254, 226, 226);
                    pulsado = Color.FromArgb(252, 165, 165);
                    break;
                default: // neutro
                    fondo = Color.FromArgb(241, 245, 249);
                    textoColor = Color.FromArgb(51, 65, 85);
                    hover = Color.FromArgb(226, 232, 240);
                    pulsado = Color.FromArgb(203, 213, 225);
                    break;
            }
            b.BackColor = fondo;
            b.ForeColor = textoColor;
            b.FlatAppearance.MouseOverBackColor = hover;
            b.FlatAppearance.MouseDownBackColor = pulsado;
            b.Cursor = Cursors.Hand;
            // Un boton deshabilitado debe verse apagado, no como si se pudiera pulsar.
            b.EnabledChanged += delegate
            {
                if (b.Enabled)
                {
                    b.BackColor = fondo;
                    b.ForeColor = textoColor;
                    b.FlatAppearance.MouseOverBackColor = hover;
                    b.FlatAppearance.MouseDownBackColor = pulsado;
                    b.Cursor = Cursors.Hand;
                }
                else
                {
                    b.BackColor = Color.FromArgb(241, 245, 249);
                    b.ForeColor = Color.FromArgb(148, 163, 184);
                    b.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
                    b.FlatAppearance.MouseDownBackColor = Color.FromArgb(241, 245, 249);
                    b.Cursor = Cursors.Default;
                }
            };
            return b;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (tip != null) tip.Dispose();
            base.OnFormClosed(e);
        }

        void EstablecerEstado(string texto, bool exito)
        {
            lblEstado.ForeColor = exito ? Color.FromArgb(21, 128, 61) : Color.FromArgb(100, 116, 139);
            lblEstado.Text = texto;
        }

        void MostrarError(string error)
        {
            if (string.IsNullOrEmpty(error)) return;
            MessageBox.Show(this, error, Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void SeleccionarTecla(int vk)
        {
            vkSeleccionado = Teclas.Normalizar(vk);
            ActualizarDetalle();
        }

        void ActualizarDetalle()
        {
            bool hay = vkSeleccionado > 0;
            string ruta = hay ? ventana.RutaDeTecla(vkSeleccionado) : null;
            bool silenciada = ruta != null && ruta.Length == 0;
            string full = (ruta != null && !silenciada) ? ventana.ResolverRuta(ruta) : null;
            if (hay)
            {
                lblSelTitulo.Text = Loc.T("Tecla seleccionada: ", "Selected key: ") + Teclas.Nombre(vkSeleccionado);
                if (silenciada)
                {
                    lblSelInfo.Text = Loc.T(
                        "Sin sonido: tecla silenciada. \u00ABQuitar\u00BB borra el silencio guardado.",
                        "No sound: muted key. \u201CRemove\u201D clears the saved mute.");
                    lblSelInfo.ForeColor = Color.FromArgb(100, 116, 139);
                }
                else if (ruta != null)
                {
                    if (full != null)
                    {
                        lblSelInfo.Text = Loc.T("Sonido propio: ", "Custom sound: ") + Path.GetFileName(full);
                        lblSelInfo.ForeColor = Color.FromArgb(100, 116, 139);
                    }
                    else
                    {
                        lblSelInfo.Text = Loc.T("No se encuentra: ", "Not found: ") + Path.GetFileName(ruta);
                        lblSelInfo.ForeColor = Color.FromArgb(220, 38, 38);
                    }
                }
                else
                {
                    lblSelInfo.Text = Loc.T(
                        "Sin sonido. Pulsa \u00ABElegir sonido\u2026\u00BB para darle uno propio.",
                        "No sound. Click \u201CChoose sound\u2026\u201D to give it its own sound.");
                    lblSelInfo.ForeColor = Color.FromArgb(100, 116, 139);
                }
            }
            else
            {
                lblSelTitulo.Text = Loc.T("Ninguna tecla seleccionada", "No key selected");
                lblSelInfo.Text = Loc.T("Haz clic en una tecla del teclado para ver o cambiar su sonido.",
                                        "Click a key on the keyboard to view or change its sound.");
                lblSelInfo.ForeColor = Color.FromArgb(100, 116, 139);
            }
            btnElegir.Enabled = hay;
            btnProbar.Enabled = full != null;
            btnQuitar.Enabled = ruta != null;
            btnSinSonido.Enabled = hay && !silenciada;
            btnQuitarTeclado.Enabled = ventana.HaySonidoDeTeclado;

            Dictionary<int, string> claves = ventana.ObtenerTeclas();
            List<int> asignadas = new List<int>();
            List<int> silenciadas = new List<int>();
            foreach (KeyValuePair<int, string> par in claves)
            {
                if (string.IsNullOrEmpty(par.Value)) silenciadas.Add(par.Key);
                else asignadas.Add(par.Key);
            }
            teclado.EstablecerEstado(vkSeleccionado, asignadas, silenciadas);
        }

        void ElegirParaSeleccionada()
        {
            if (vkSeleccionado <= 0) return;
            int vk = vkSeleccionado;
            string archivo = ventana.ElegirArchivoAudio(this, ventana.RutaDeTecla(vk),
                Loc.T("Elegir sonido para la tecla ", "Choose a sound for key ") + Teclas.Nombre(vk));
            if (archivo == null) return;
            string error;
            if (ventana.AsignarSonidoATecla(vk, archivo, out error))
            {
                ActualizarDetalle();
                EstablecerEstado(Loc.T("Sonido guardado para ", "Sound saved for ") + Teclas.Nombre(vk), true);
            }
            else
            {
                MostrarError(error);
            }
        }

        void ProbarSeleccionada()
        {
            if (vkSeleccionado <= 0) return;
            string error;
            if (ventana.ProbarSonidoDeTecla(vkSeleccionado, out error))
                EstablecerEstado(Loc.T("Reproduciendo ", "Playing ") + Teclas.Nombre(vkSeleccionado), true);
            else
                MostrarError(error);
        }

        void QuitarSeleccionada()
        {
            if (vkSeleccionado <= 0) return;
            string nombre = Teclas.Nombre(vkSeleccionado);
            string ruta = ventana.RutaDeTecla(vkSeleccionado);
            bool eraSilenciada = ruta != null && ruta.Length == 0;
            ventana.QuitarSonidoDeTecla(vkSeleccionado);
            ActualizarDetalle();
            if (eraSilenciada)
                EstablecerEstado(Loc.T("Silencio quitado de ", "Mute removed from ") + nombre, false);
            else
                EstablecerEstado(Loc.T("Sonido quitado de ", "Sound removed from ") + nombre, false);
        }

        void SilenciarSeleccionada()
        {
            if (vkSeleccionado <= 0) return;
            string nombre = Teclas.Nombre(vkSeleccionado);
            ventana.SilenciarTecla(vkSeleccionado);
            ActualizarDetalle();
            EstablecerEstado(Loc.T("Tecla silenciada: ", "Key muted: ") + nombre, false);
        }

        void UnSonidoParaTodoElTeclado()
        {
            Dictionary<int, string> claves = ventana.ObtenerTeclas();
            if (claves.Count > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    Loc.T("Se quitar\u00E1n los sonidos propios y las teclas silenciadas (" + claves.Count + ") y todo el teclado usar\u00E1 un solo sonido.\n\n\u00BFContinuar?",
                          "The custom sounds and muted keys (" + claves.Count + ") will be removed and the whole keyboard will use one sound.\n\nContinue?"),
                    Loc.Titulo, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes)
                {
                    EstablecerEstado(Loc.T("Sin cambios", "No changes"), false);
                    return;
                }
            }
            string archivo = ventana.ElegirArchivoAudio(this, null,
                Loc.T("Elegir un sonido para todo el teclado", "Choose one sound for the whole keyboard"));
            if (archivo == null)
            {
                EstablecerEstado(Loc.T("Sin cambios", "No changes"), false);
                return;
            }
            string error;
            if (ventana.AplicarSonidoATodoElTeclado(archivo, teclado.ObtenerTodasLasTeclas(), out error))
            {
                ActualizarDetalle();
                EstablecerEstado(Loc.T("Todo el teclado usa: ", "Every key now uses: ") + Path.GetFileName(archivo), true);
            }
            else
            {
                MostrarError(error);
            }
        }

        void QuitarSonidoDeTodoElTeclado()
        {
            if (!ventana.HaySonidoDeTeclado)
            {
                EstablecerEstado(Loc.T("El teclado ya está sin sonido", "The keyboard is already silent"), false);
                return;
            }
            Dictionary<int, string> claves = ventana.ObtenerTeclas();
            if (claves.Count > 0)
            {
                DialogResult r = MessageBox.Show(this,
                    Loc.T("Se quitar\u00E1n los sonidos propios y las teclas silenciadas (" + claves.Count + "). Todo el teclado quedar\u00E1 sin sonido.\n\n\u00BFContinuar?",
                          "The custom sounds and muted keys (" + claves.Count + ") will be removed. The whole keyboard will be silent.\n\nContinue?"),
                    Loc.Titulo, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes)
                {
                    EstablecerEstado(Loc.T("Sin cambios", "No changes"), false);
                    return;
                }
            }
            ventana.QuitarSonidoDeTodoElTeclado();
            ActualizarDetalle();
            EstablecerEstado(Loc.T("Teclado sin sonido: sonidos por tecla eliminados",
                                   "Keyboard muted: per-key sounds removed"), true);
        }

        void CapturarOtraTecla()
        {
            int crudo;
            ventana.CapturandoTecla = true;
            try
            {
                crudo = DialogoCapturarTecla.Capturar(this);
            }
            finally
            {
                ventana.CapturandoTecla = false;
            }
            if (crudo == 0)
            {
                EstablecerEstado(Loc.T("Captura cancelada", "Capture cancelled"), false);
                return;
            }
            vkSeleccionado = Teclas.Normalizar(crudo);
            ActualizarDetalle();
            EstablecerEstado(Loc.T("Tecla seleccionada: ", "Selected key: ") + Teclas.Nombre(vkSeleccionado), false);
        }
    }


    // -------------------------------------------------- Captura de una tecla
    class DialogoCapturarTecla : Form
    {
        IntPtr hHook = IntPtr.Zero;
        Nativo.LowLevelProc hookProc;
        int tecla = 0;
        bool decidido = false;

        public int Tecla
        {
            get { return tecla; }
        }

        public static int Capturar(IWin32Window propietario)
        {
            using (DialogoCapturarTecla dlg = new DialogoCapturarTecla(propietario as Form))
            {
                DialogResult r = propietario != null ? dlg.ShowDialog(propietario) : dlg.ShowDialog();
                if (r == DialogResult.OK) return dlg.Tecla;
                return 0;
            }
        }

        public DialogoCapturarTecla(Form propietario)
        {
            Text = Loc.T("Elegir tecla", "Choose key");
            ClientSize = new Size(420, 150);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9f);
            KeyPreview = true;
            if (propietario != null)
            {
                try { Icon = propietario.Icon; } catch { }
            }

            Panel franja = new Panel();
            franja.Dock = DockStyle.Top;
            franja.Height = 5;
            franja.BackColor = Color.FromArgb(79, 70, 229);
            Controls.Add(franja);

            Label lblTitulo = new Label();
            lblTitulo.AutoSize = true;
            lblTitulo.Location = new Point(24, 24);
            lblTitulo.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            lblTitulo.ForeColor = Color.FromArgb(15, 23, 42);
            lblTitulo.BackColor = Color.White;
            lblTitulo.Text = Loc.T("Pulsa la tecla que quieras", "Press the key you want");
            Controls.Add(lblTitulo);

            Label lblSub = new Label();
            lblSub.AutoSize = false;
            lblSub.Location = new Point(24, 62);
            lblSub.Size = new Size(372, 48);
            lblSub.Font = new Font("Segoe UI", 9f);
            lblSub.ForeColor = Color.FromArgb(100, 116, 139);
            lblSub.BackColor = Color.White;
            lblSub.Text = Loc.T("Se asignar\u00E1 un sonido propio a esa tecla.\nPulsa Esc para cancelar.",
                                "That key will get its own sound.\nPress Esc to cancel.");
            Controls.Add(lblSub);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            hookProc = HookTeclado;
            hHook = Nativo.SetWindowsHookEx(Nativo.WH_KEYBOARD_LL, hookProc, Nativo.GetModuleHandle(null), 0);
            if (hHook == IntPtr.Zero)
                Log.Error("No se pudo instalar hook de captura de tecla: " + Marshal.GetLastWin32Error());
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DesinstalarHook();
            base.OnFormClosed(e);
        }

        void DesinstalarHook()
        {
            if (hHook != IntPtr.Zero)
            {
                Nativo.UnhookWindowsHookEx(hHook);
                hHook = IntPtr.Zero;
            }
            hookProc = null;
        }

        IntPtr HookTeclado(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    int msg = wParam.ToInt32();
                    if (msg == Nativo.WM_KEYDOWN || msg == Nativo.WM_SYSKEYDOWN)
                    {
                        Nativo.KBDLLHOOKSTRUCT kb = (Nativo.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Nativo.KBDLLHOOKSTRUCT));
                        if (!decidido)
                        {
                            int vk = Teclas.VkFisico((int)kb.vkCode, (int)kb.scanCode, kb.flags);
                            if (vk == 0x1B) Escoger(0);
                            else if (Teclas.EsValida(vk)) Escoger(Teclas.Normalizar(vk));
                        }
                    }
                    // Mientras se captura, ninguna tecla llega a otras ventanas.
                    return (IntPtr)1;
                }
                catch (Exception ex)
                {
                    Log.Escribir("Error capturando tecla: " + ex.Message);
                }
            }
            return Nativo.CallNextHookEx(hHook, nCode, wParam, lParam);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (decidido) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape) Escoger(0);
            else if (Teclas.EsValida(e.KeyValue)) Escoger(Teclas.Normalizar(e.KeyValue));
        }

        void Escoger(int vk)
        {
            if (decidido) return;
            decidido = true;
            tecla = vk;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    DialogResult = vk > 0 ? DialogResult.OK : DialogResult.Cancel;
                    if (!IsDisposed && Visible) Close();
                });
            }
            catch (Exception ex)
            {
                Log.Escribir("Error cerrando captura de tecla: " + ex.Message);
            }
        }
    }

    // -------------------------------------------------------------- Programa
    static class Program
    {
        public const string NOMBRE_EVENTO = "SonidosDeEntrada_Mostrar_8F2A";

        [STAThread]
        static void Main(string[] args)
        {
            Nativo.FijarSinConcienciaDpi();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                Log.Error("Excepcion de interfaz: " + e.Exception);
                try
                {
                    MessageBox.Show(
                        Loc.T("Ocurrio un error inesperado en la aplicacion.\n\n",
                              "An unexpected error occurred in the application.\n\n") +
                        e.Exception.Message +
                        Loc.T("\n\nSe guardo el detalle en error.log.", "\n\nDetails were saved to error.log."),
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Log.Error("Excepcion no controlada: " +
                    (e.ExceptionObject == null ? "(desconocida)" : e.ExceptionObject.ToString()));
            };

            try
            {
                Ejecutar(args);
            }
            catch (Exception ex)
            {
                Log.Error("Error al iniciar: " + ex);
                try
                {
                    MessageBox.Show(
                        Loc.T("No se pudo iniciar Sonidos de Entrada.\n\n", "Sonidos de Entrada could not start.\n\n") +
                        ex.Message +
                        Loc.T("\n\nSe guardo el detalle en error.log junto a la aplicacion.",
                              "\n\nDetails were saved to error.log next to the application."),
                        Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
        }

        static void Ejecutar(string[] args)
        {
            string testAudio = null;
            bool forzarWpf = false;
            bool minimizado = false;
            int volumenPrueba = 100;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--minimizado") minimizado = true;
                else if (a == "--wpf") forzarWpf = true;
                else if (a == "--volumen" && i + 1 < args.Length)
                {
                    int v;
                    if (int.TryParse(args[i + 1], out v)) volumenPrueba = v;
                    i++;
                }
                else if (a == "--test-audio" && i + 1 < args.Length)
                {
                    testAudio = args[i + 1];
                    i++;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (testAudio != null)
            {
                EjecutarPruebaAudio(testAudio, forzarWpf, volumenPrueba);
                return;
            }

            // Una sola instancia: si ya esta abierta, se restaura su ventana
            bool creadoNuevo;
            using (System.Threading.Mutex mutex = new System.Threading.Mutex(true, "SonidosDeEntrada_InstanciaUnica", out creadoNuevo))
            {
                if (!creadoNuevo)
                {
                    // Primero se avisa por evento (funciona aunque la ventana este oculta).
                    // Si la otra instancia aun no existe, se reintenta durante unos segundos.
                    bool avisada = false;
                    for (int intento = 0; intento < 24; intento++)
                    {
                        if (SenalarInstanciaExistente())
                        {
                            avisada = true;
                            break;
                        }
                        IntPtr existente = BuscarVentanaExistente();
                        if (existente != IntPtr.Zero)
                        {
                            Nativo.PostMessage(existente, Nativo.WM_MOSTRAR_APP, IntPtr.Zero, IntPtr.Zero);
                            Nativo.ShowWindow(existente, 9);
                            Nativo.SetForegroundWindow(existente);
                            avisada = true;
                            break;
                        }
                        System.Threading.Thread.Sleep(250);
                    }
                    if (!avisada)
                    {
                        Log.Error("No se encontro la ventana de la instancia existente.");
                        MessageBox.Show(
                            Loc.T("Sonidos de Entrada ya esta abierto.\n\nBusca su icono en la bandeja del sistema (junto al reloj).",
                                  "Sonidos de Entrada is already running.\n\nLook for its icon in the notification area (next to the clock)."),
                            Loc.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return;
                }
                Application.Run(new VentanaPrincipal(minimizado));
            }
        }

        static bool SenalarInstanciaExistente()
        {
            try
            {
                using (System.Threading.EventWaitHandle ev =
                       System.Threading.EventWaitHandle.OpenExisting(NOMBRE_EVENTO))
                {
                    ev.Set();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        static IntPtr BuscarVentanaExistente()
        {
            IntPtr encontrada = Nativo.FindWindow(null, "Sonidos de Entrada");
            if (encontrada == IntPtr.Zero) encontrada = Nativo.FindWindow(null, "Input Sounds");
            if (encontrada != IntPtr.Zero) return encontrada;

            IntPtr resultado = IntPtr.Zero;
            try
            {
                uint propio = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                string nombre = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
                Nativo.EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    uint pid;
                    Nativo.GetWindowThreadProcessId(h, out pid);
                    if (pid == 0 || pid == propio) return true;
                    try
                    {
                        if (!string.Equals(System.Diagnostics.Process.GetProcessById((int)pid).ProcessName,
                                           nombre, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch
                    {
                        return true;
                    }
                    if (Nativo.GetWindowTextLength(h) <= 0) return true;
                    resultado = h;
                    return false;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Log.Error("Error buscando la ventana existente: " + ex.Message);
            }
            return resultado;
        }

        // Modo de diagnostico: Sonidos.exe --test-audio archivo [--wpf]
        static void EjecutarPruebaAudio(string archivo, bool forzarWpf, int volumenPrueba)
        {
            Environment.ExitCode = 1;
            AudioEngine.Volumen = volumenPrueba;
            Form f = new Form();
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-4000, -4000);
            f.Size = new Size(10, 10);
            f.Show();

            bool huboError = false;
            AudioEngine.Error = delegate(string m)
            {
                huboError = true;
                Log.Escribir("test-audio error asincrono: " + m);
            };
            try
            {
                if (forzarWpf) AudioEngine.ReproducirConWpf(archivo);
                else AudioEngine.Reproducir(archivo);
                Log.Escribir("test-audio lanzado: " + archivo + (forzarWpf ? " [wpf]" : ""));
            }
            catch (Exception ex)
            {
                huboError = true;
                Log.Escribir("test-audio excepcion: " + ex.Message);
            }

            Timer t = new Timer();
            t.Interval = 2200;
            t.Tick += delegate
            {
                t.Stop();
                f.Close();
            };
            t.Start();
            Application.Run(f);
            AudioEngine.Cerrar();
            Environment.ExitCode = huboError ? 1 : 0;
        }
    }
}
