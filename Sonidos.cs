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

        public bool Disponible { get; private set; }
        public string MotivoNoDisponible { get; private set; }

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

        // Los WAV cortos (<= 30 s) van al mezclador: latencia baja y cada pulsacion
        // suena completa aunque se solape con otras. El resto usa MediaPlayer en pool.
        public static void Reproducir(string ruta)
        {
            string ext = Path.GetExtension(ruta).ToLowerInvariant();
            if (ext == ".wav" && mezclador.Disponible)
            {
                try
                {
                    SonidoPcm pcm;
                    if (!pcmCache.TryGetValue(ruta, out pcm))
                    {
                        pcm = LectorWav.Cargar(ruta);
                        pcmCache[ruta] = pcm;
                    }
                    mezclador.Reproducir(pcm);
                    Log.Escribir("audio mixer -> " + Path.GetFileName(ruta));
                    return;
                }
                catch (NotSupportedException ex)
                {
                    Log.Escribir("WAV fuera del mezclador (" + ex.Message + "); se usa MediaPlayer");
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
            mp.Volume = 1.0;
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
            foreach (string r in new List<string>(poolsMedia.Keys)) Liberar(r);
        }

        public static void Cerrar()
        {
            DetenerTodo();
            mezclador.Cerrar();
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
                case "tecla": return T("Cualquier tecla", "Any key");
                default: return id;
            }
        }
    }

    // ------------------------------------------------------------ P/Invoke
    static class Nativo
    {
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
        readonly HashSet<int> teclasPulsadas = new HashSet<int>();

        bool activado = true;
        bool cargandoInicio = false;
        bool salirDeVerdad = false;
        bool avisoBandejaMostrado = false;
        bool cursorSobreProbar = false;
        bool menuBandejaArmado = false;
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
        ToggleSwitch interruptorGlobal;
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
            eventos.Add(new Evento("tecla", "Cualquier tecla", @"sonidos\tecla.wav", true));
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
                        Loc.Idioma = partes[2].Trim().ToLowerInvariant() == "en" ? "en" : "es";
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
                sb.AppendLine("# Format: @settings|enabled(1/0)|language(es/en)");
                sb.AppendLine("#         id|enabled(1/0)|sound_path");
                sb.Append("@ajustes|").Append(activado ? '1' : '0').Append('|')
                  .Append(Loc.Idioma).AppendLine();
                foreach (Evento ev in eventos)
                {
                    sb.Append(ev.Id).Append('|').Append(ev.Activo ? '1' : '0').Append('|')
                      .Append(Relativizar(ev.Ruta)).AppendLine();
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
                string full = Path.GetFullPath(ruta);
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
            lblEstadoSub.Size = new Size(415, 18);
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
            tooltip.SetToolTip(btnUnSonido, Loc.T("Elegir un sonido y aplicarlo a todas las acciones",
                                                 "Choose one sound and apply it to every action"));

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
            lblPie.Text = Loc.T("Arrastra un audio a cada fila  \u00B7  WAV, MP3, WMA, M4A, FLAC u OGG",
                                "Drag an audio file onto each row  \u00B7  WAV, MP3, WMA, M4A, FLAC or OGG");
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

        void AplicarIdioma()
        {
            Text = Loc.Titulo;
            lblIdioma.Text = Loc.T("Idioma", "Language");
            lblIdioma.Location = new Point(508 - lblIdioma.Width, 17);
            foreach (Evento ev in eventos) ev.Nombre = Loc.NombreEvento(ev.Id);
            lblSeccion.Text = Loc.T("\u00BFQU\u00C9 DEBE SONAR?", "WHAT SHOULD PLAY?");
            chkInicio.Text = Loc.T("Iniciar con Windows", "Start with Windows");
            lblPie.Text = Loc.T("Arrastra un audio a cada fila  \u00B7  WAV, MP3, WMA, M4A, FLAC u OGG",
                                "Drag an audio file onto each row  \u00B7  WAV, MP3, WMA, M4A, FLAC or OGG");
            lblPie.Location = new Point(616 - lblPie.Width, 603);
            btnUnSonido.Text = Loc.T("Un sonido para todo", "One sound for all");
            tooltip.SetToolTip(btnUnSonido, Loc.T("Elegir un sonido y aplicarlo a todas las acciones",
                                                 "Choose one sound and apply it to every action"));
            foreach (FilaEvento fila in filas.Values) fila.AplicarIdioma();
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

        public void ElegirSonido(Evento ev)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = Loc.T("Elegir sonido para: ", "Choose a sound for: ") + ev.Nombre;
                dlg.Filter = FiltroAudio();
                dlg.CheckFileExists = true;
                try
                {
                    string actual = ResolverRuta(ev.Ruta);
                    if (actual != null)
                    {
                        dlg.InitialDirectory = Path.GetDirectoryName(actual);
                        dlg.FileName = Path.GetFileName(actual);
                    }
                }
                catch { }
                if (dlg.ShowDialog(this) == DialogResult.OK) AsignarSonido(ev, dlg.FileName);
            }
        }

        void ElegirSonidoParaTodo()
        {
            ElegirSonidoParaTodo(false);
        }

        void ElegirSonidoParaTodo(bool desdeBandeja)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = Loc.T("Elegir un sonido para todas las acciones", "Choose one sound for every action");
                dlg.Filter = FiltroAudio();
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(this) == DialogResult.OK) AplicarSonidoATodos(dlg.FileName, desdeBandeja);
            }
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
                Log.Escribir("Sonido aplicado a todas las acciones -> " + ruta);
                MostrarExito(Loc.T("Sonido aplicado a todas las acciones", "Sound applied to every action"));
                if (avisarBandeja && notifyIcon != null)
                {
                    notifyIcon.ShowBalloonTip(3000, Loc.Titulo,
                        Loc.T("Sonido aplicado a todas las acciones", "Sound applied to every action"),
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
                    int msg = wParam.ToInt32();
                    if (msg == Nativo.WM_KEYDOWN || msg == Nativo.WM_SYSKEYDOWN ||
                        msg == Nativo.WM_KEYUP || msg == Nativo.WM_SYSKEYUP)
                    {
                        Nativo.KBDLLHOOKSTRUCT kb = (Nativo.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Nativo.KBDLLHOOKSTRUCT));
                        int vk = (int)kb.vkCode;
                        bool inyectado = (kb.flags & 0x10) != 0;
                        bool abajo = (msg == Nativo.WM_KEYDOWN || msg == Nativo.WM_SYSKEYDOWN);
                        if (abajo)
                        {
                            if (teclasPulsadas.Add(vk)) Disparar("tecla", inyectado);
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

    // -------------------------------------------------------------- Programa
    static class Program
    {
        public const string NOMBRE_EVENTO = "SonidosDeEntrada_Mostrar_8F2A";

        [STAThread]
        static void Main(string[] args)
        {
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
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--minimizado") minimizado = true;
                else if (a == "--wpf") forzarWpf = true;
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
                EjecutarPruebaAudio(testAudio, forzarWpf);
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
        static void EjecutarPruebaAudio(string archivo, bool forzarWpf)
        {
            Environment.ExitCode = 1;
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
