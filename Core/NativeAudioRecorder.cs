using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AuraWindows.Core
{
    /// <summary>
    /// Lightweight, zero-dependency Windows 11 microphone recorder using Win32 winmm.dll (16kHz, 16-bit Mono PCM).
    /// Provides real-time RMS audio levels for voice-reactive animations and automatic silence detection (VAD).
    /// </summary>
    public sealed class NativeAudioRecorder : IDisposable
    {
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WHDR_DONE = 0x00000001;
        private const int WAVE_MAPPER = -1;
        private const int SampleRate = 16000;   
        private const ushort BitsPerSample = 16;
        private const ushort Channels = 1;
        private const int BufferCount = 4;
        private const int BufferBytes = 3200; // 100ms chunks at 16kHz 16-bit mono

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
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
        private struct WAVEHDR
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

        [DllImport("winmm.dll", SetLastError = true)]
        private static extern int waveInOpen(out IntPtr hWaveIn, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hWaveIn);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hWaveIn);

        public event Action<double>? OnAudioLevel;

        private CancellationTokenSource? _stopCts;
        private volatile bool _isRecording;

        public bool IsRecording => _isRecording;

        public void StopEarly()
        {
            try { _stopCts?.Cancel(); } catch { }
        }

        /// <summary>
        /// Records from the default Windows microphone until StopEarly() is called,
        /// silence is detected after speech (~1.6s), or maxDurationMs expires.
        /// Returns a complete RIFF/WAVE byte array, or null if nothing was recorded.
        /// </summary>
        public Task<byte[]?> RecordWavAsync(int maxDurationMs = 22000, int silenceTimeoutMs = 1650, int initialNoSpeechTimeoutMs = 7500)
        {
            StopEarly();
            _stopCts = new CancellationTokenSource();
            var ct = _stopCts.Token;

            return Task.Run<byte[]?>(() =>
            {
                IntPtr hWaveIn = IntPtr.Zero;
                var hdrPtrs = new IntPtr[BufferCount];
                var bufHandles = new GCHandle[BufferCount];
                var buffers = new byte[BufferCount][];
                using var doneEvent = new AutoResetEvent(false);
                using var pcmStream = new MemoryStream(64 * 1024);

                int hdrSize = Marshal.SizeOf<WAVEHDR>();
                _isRecording = true;

                try
                {
                    var fmt = new WAVEFORMATEX
                    {
                        wFormatTag = 1, // PCM
                        nChannels = Channels,
                        nSamplesPerSec = SampleRate,
                        wBitsPerSample = BitsPerSample,
                        nBlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                        nAvgBytesPerSec = (uint)(SampleRate * Channels * (BitsPerSample / 8)),
                        cbSize = 0
                    };

                    IntPtr eventHandle = doneEvent.SafeWaitHandle.DangerousGetHandle();
                    int openRes = waveInOpen(out hWaveIn, WAVE_MAPPER, ref fmt, eventHandle, IntPtr.Zero, CALLBACK_EVENT);
                    if (openRes != 0 || hWaveIn == IntPtr.Zero)
                    {
                        throw new InvalidOperationException($"Mikrofon konnte nicht geöffnet werden (WinMM Code {openRes}).");
                    }

                    for (int i = 0; i < BufferCount; i++)
                    {
                        buffers[i] = new byte[BufferBytes];
                        bufHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                        hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);

                        var hdr = new WAVEHDR
                        {
                            lpData = bufHandles[i].AddrOfPinnedObject(),
                            dwBufferLength = BufferBytes
                        };
                        Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                        waveInPrepareHeader(hWaveIn, hdrPtrs[i], hdrSize);
                        waveInAddBuffer(hWaveIn, hdrPtrs[i], hdrSize);
                    }

                    if (waveInStart(hWaveIn) != 0)
                        throw new InvalidOperationException("Audio-Aufnahme konnte nicht gestartet werden.");

                    long startMs = Environment.TickCount64;
                    long lastSpeechMs = startMs;
                    bool speechDetected = false;

                    while (!ct.IsCancellationRequested)
                    {
                        doneEvent.WaitOne(110);
                        long nowMs = Environment.TickCount64;

                        for (int i = 0; i < BufferCount; i++)
                        {
                            var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[i]);
                            if ((hdr.dwFlags & WHDR_DONE) == 0) continue;

                            int recorded = (int)Math.Min(hdr.dwBytesRecorded, BufferBytes);
                            if (recorded > 0)
                            {
                                pcmStream.Write(buffers[i], 0, recorded);
                                double rms = ComputeRms16Bit(buffers[i], recorded);
                                OnAudioLevel?.Invoke(Math.Clamp(rms * 5.2, 0.0, 1.0));

                                if (rms > 0.020)
                                {
                                    speechDetected = true;
                                    lastSpeechMs = nowMs;
                                }
                            }

                            if (!ct.IsCancellationRequested)
                            {
                                hdr.dwBytesRecorded = 0;
                                hdr.dwFlags &= ~WHDR_DONE;
                                Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                                waveInAddBuffer(hWaveIn, hdrPtrs[i], hdrSize);
                            }
                        }

                        if (nowMs - startMs >= maxDurationMs) break;
                        if (speechDetected && (nowMs - lastSpeechMs >= silenceTimeoutMs)) break;
                        if (!speechDetected && (nowMs - startMs >= initialNoSpeechTimeoutMs)) break;
                    }

                    waveInStop(hWaveIn);
                    waveInReset(hWaveIn);

                    // Collect any final flushed samples
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (hdrPtrs[i] == IntPtr.Zero) continue;
                        var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[i]);
                        int recorded = (int)Math.Min(hdr.dwBytesRecorded, BufferBytes);
                        if (recorded > 0 && (hdr.dwFlags & WHDR_DONE) != 0)
                            pcmStream.Write(buffers[i], 0, recorded);
                    }

                    if (pcmStream.Length < 1600) return null; // < 50ms of audio
                    return WrapAsWav(pcmStream.ToArray());
                }
                finally
                {
                    _isRecording = false;
                    OnAudioLevel?.Invoke(0.0);

                    if (hWaveIn != IntPtr.Zero)
                    {
                        try { waveInReset(hWaveIn); } catch { }
                        for (int i = 0; i < BufferCount; i++)
                        {
                            if (hdrPtrs[i] != IntPtr.Zero)
                            {
                                try { waveInUnprepareHeader(hWaveIn, hdrPtrs[i], hdrSize); } catch { }
                            }
                        }
                        try { waveInClose(hWaveIn); } catch { }
                    }

                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (hdrPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtrs[i]);
                        if (bufHandles[i].IsAllocated) bufHandles[i].Free();
                    }
                }
            });
        }

        private static double ComputeRms16Bit(byte[] buffer, int byteCount)
        {
            int samples = byteCount / 2;
            if (samples <= 0) return 0.0;
            double sumSq = 0.0;
            for (int i = 0; i < byteCount - 1; i += 2)
            {
                short s = (short)(buffer[i] | (buffer[i + 1] << 8));
                double norm = s / 32768.0;
                sumSq += norm * norm;
            }
            return Math.Sqrt(sumSq / samples);
        }

        private static byte[] WrapAsWav(byte[] pcm)
        {
            using var ms = new MemoryStream(44 + pcm.Length);
            using var bw = new BinaryWriter(ms, Encoding.ASCII);
            int byteRate = SampleRate * Channels * (BitsPerSample / 8);
            short blockAlign = (short)(Channels * (BitsPerSample / 8));

            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + pcm.Length);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write(Channels);
            bw.Write(SampleRate);
            bw.Write(byteRate);
            bw.Write(blockAlign);
            bw.Write(BitsPerSample);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(pcm.Length);
            bw.Write(pcm);
            return ms.ToArray();
        }

        public void Dispose()
        {
            StopEarly();
            _stopCts?.Dispose();
        }
    }
}
