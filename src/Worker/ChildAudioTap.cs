using System.Runtime.InteropServices;
using System.Text;

namespace AlongDesk;

internal sealed class ChildAudioTap
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid SubFormatIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubFormatPcm = new("00000001-0000-0010-8000-00aa00389b71");

    public object Status()
    {
        if (!TryOpenClient(out IMMDeviceEnumerator? enumerator, out IMMDevice? device, out IAudioClient? client,
            out WaveFormat fmt, out string? endpointId, out string? errorReason))
        {
            return new { available = false, reason = errorReason };
        }
        try
        {
            return new
            {
                available = true,
                endpointId,
                sampleRate = (int)fmt.SampleRate,
                channels = (int)fmt.Channels,
                bitsPerSample = (int)fmt.BitsPerSample,
                isFloat = fmt.IsFloat
            };
        }
        finally
        {
            Cleanup(enumerator, device, client, null, fmt.RawPtr);
        }
    }

    public async Task<object> SampleAsync(int durationMs, bool includeWavBase64, CancellationToken cancellation)
    {
        if (durationMs is < 50 or > 5000) throw new ArgumentException("durationMs must be 50..5000.");
        if (!TryOpenClient(out IMMDeviceEnumerator? enumerator, out IMMDevice? device, out IAudioClient? client,
            out WaveFormat fmt, out string? endpointId, out string? errorReason))
        {
            throw new ApiException("audio_unavailable", errorReason ?? "No active child-session audio endpoint.");
        }

        IAudioCaptureClient? capture = null;
        try
        {
            const uint AudClntStreamFlagsLoopback = 0x00020000;
            int hr = client!.Initialize(0 /* Shared */, AudClntStreamFlagsLoopback, 10_000_000, 0, fmt.RawPtr, Guid.Empty);
            if (hr != 0) throw new ApiException("audio_unavailable", $"IAudioClient.Initialize failed (0x{hr:X8}).");

            Guid captureIid = IidIAudioCaptureClient;
            hr = client.GetService(ref captureIid, out object? captureObj);
            if (hr != 0 || captureObj is not IAudioCaptureClient cc)
                throw new ApiException("audio_unavailable", $"IAudioCaptureClient unavailable (0x{hr:X8}).");
            capture = cc;

            hr = client.Start();
            if (hr != 0) throw new ApiException("audio_unavailable", $"IAudioClient.Start failed (0x{hr:X8}).");

            List<float> monoSamples = [];
            List<short>? wavPcm = includeWavBase64 ? [] : null;
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(durationMs);
            int totalFrames = 0;

            while (DateTimeOffset.UtcNow < deadline && !cancellation.IsCancellationRequested)
            {
                if (capture.GetNextPacketSize(out uint packetFrames) != 0) break;
                if (packetFrames == 0)
                {
                    await Task.Delay(10, cancellation).ConfigureAwait(false);
                    continue;
                }
                while (packetFrames > 0)
                {
                    hr = capture.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                    if (hr != 0) break;
                    try
                    {
                        bool silent = (flags & 2u) != 0;
                        int frames = (int)numFrames;
                        totalFrames += frames;
                        ExtractFrames(dataPtr, frames, fmt, silent, monoSamples, wavPcm);
                    }
                    finally { capture.ReleaseBuffer(numFrames); }
                    if (capture.GetNextPacketSize(out packetFrames) != 0) break;
                }
            }
            client.Stop();

            double sumSq = 0, peak = 0;
            foreach (float s in monoSamples)
            {
                double abs = Math.Abs(s);
                if (abs > peak) peak = abs;
                sumSq += (double)s * s;
            }
            double rms = monoSamples.Count > 0 ? Math.Sqrt(sumSq / monoSamples.Count) : 0;
            double dbFs = rms > 1e-6 ? Math.Round(20.0 * Math.Log10(rms), 2) : -120.0;
            (double low, double mid, double high) = ComputeBands(monoSamples);
            string? wavBase64 = wavPcm is { Count: > 0 } ? BuildWavBase64(wavPcm, (int)fmt.SampleRate, fmt.Channels) : null;

            return new
            {
                available = true,
                endpointId,
                durationMs,
                sampleRate = (int)fmt.SampleRate,
                channels = (int)fmt.Channels,
                framesCaptured = totalFrames,
                silent = peak < 0.0005,
                peak = Math.Round(peak, 5),
                rms = Math.Round(rms, 5),
                dbFs,
                lowBandEnergy = Math.Round(low, 5),
                midBandEnergy = Math.Round(mid, 5),
                highBandEnergy = Math.Round(high, 5),
                wavBase64
            };
        }
        finally
        {
            Cleanup(enumerator, device, client, capture, fmt.RawPtr);
        }
    }

    private static void ExtractFrames(IntPtr ptr, int frames, WaveFormat fmt, bool silent, List<float> mono, List<short>? wav)
    {
        int ch = fmt.Channels;
        int stride = fmt.BlockAlign;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++)
            {
                float sample = 0f;
                if (!silent)
                {
                    IntPtr samplePtr = ptr + f * stride + c * (fmt.BitsPerSample / 8);
                    if (fmt.IsFloat && fmt.BitsPerSample == 32)
                        sample = Math.Clamp(Marshal.PtrToStructure<float>(samplePtr), -1f, 1f);
                    else if (!fmt.IsFloat && fmt.BitsPerSample == 16)
                        sample = Marshal.ReadInt16(samplePtr) / 32768f;
                    else if (!fmt.IsFloat && fmt.BitsPerSample == 32)
                        sample = Marshal.ReadInt32(samplePtr) / 2147483648f;
                }
                sum += sample;
                wav?.Add((short)Math.Clamp(Math.Round(sample * 32767f), short.MinValue, short.MaxValue));
            }
            mono.Add(sum / Math.Max(1, ch));
        }
    }

    private static (double Low, double Mid, double High) ComputeBands(List<float> mono)
    {
        if (mono.Count < 8) return (0, 0, 0);
        double lp = 0, prev = mono[0], bpPrev = 0;
        double lowE = 0, midE = 0, highE = 0;
        for (int i = 0; i < mono.Count; i++)
        {
            float x = mono[i];
            lp = lp * 0.92 + x * 0.08;
            double hp = x - prev;
            prev = x;
            double mid = x - lp - hp * 0.5;
            bpPrev = bpPrev * 0.5 + mid * 0.5;
            lowE += lp * lp;
            midE += bpPrev * bpPrev;
            highE += hp * hp;
        }
        return (Math.Sqrt(lowE / mono.Count), Math.Sqrt(midE / mono.Count), Math.Sqrt(highE / mono.Count));
    }

    private static string BuildWavBase64(List<short> pcm, int sampleRate, int channels)
    {
        int dataBytes = pcm.Count * 2;
        using MemoryStream ms = new(44 + dataBytes);
        using BinaryWriter w = new(ms, Encoding.ASCII);
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (short s in pcm) w.Write(s);
        return Convert.ToBase64String(ms.ToArray());
    }

    private static bool TryOpenClient(out IMMDeviceEnumerator? enumerator, out IMMDevice? device,
        out IAudioClient? client, out WaveFormat format, out string? endpointId, out string? errorReason)
    {
        enumerator = null; device = null; client = null; format = default; endpointId = null; errorReason = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type is null) { errorReason = "MMDeviceEnumerator CLSID unavailable."; return false; }
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator is null || enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device is null)
            {
                errorReason = "No default audio render endpoint in child session (enableAudioTap=true required when host connects).";
                Cleanup(enumerator, device, client, null, IntPtr.Zero);
                return false;
            }
            device.GetId(out endpointId);
            Guid iid = IidIAudioClient;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out object? obj) != 0 || obj is not IAudioClient ac)
            {
                errorReason = "Could not activate IAudioClient.";
                Cleanup(enumerator, device, client, null, IntPtr.Zero);
                return false;
            }
            client = ac;
            if (client.GetMixFormat(out IntPtr fmtPtr) != 0 || fmtPtr == IntPtr.Zero)
            {
                errorReason = "IAudioClient.GetMixFormat failed.";
                Cleanup(enumerator, device, client, null, fmtPtr);
                return false;
            }
            ushort tag = (ushort)Marshal.ReadInt16(fmtPtr, 0);
            ushort channels = (ushort)Marshal.ReadInt16(fmtPtr, 2);
            uint sampleRate = (uint)Marshal.ReadInt32(fmtPtr, 4);
            ushort blockAlign = (ushort)Marshal.ReadInt16(fmtPtr, 12);
            ushort bits = (ushort)Marshal.ReadInt16(fmtPtr, 14);
            bool isFloat = tag == 3;
            if (tag == 0xFFFE)
            {
                Guid sub = Marshal.PtrToStructure<Guid>(fmtPtr + 24);
                isFloat = sub == SubFormatIeeeFloat;
                if (!isFloat && sub != SubFormatPcm)
                {
                    errorReason = $"Unsupported extensible wave format: {sub}.";
                    Cleanup(enumerator, device, client, null, fmtPtr);
                    return false;
                }
            }
            format = new(fmtPtr, channels, sampleRate, blockAlign, bits, isFloat);
            return true;
        }
        catch (Exception ex)
        {
            errorReason = ex.GetBaseException().Message;
            Cleanup(enumerator, device, client, null, format.RawPtr);
            enumerator = null; device = null; client = null;
            return false;
        }
    }

    private static void Cleanup(object? enumerator, object? device, object? client, object? capture, IntPtr fmt)
    {
        if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
        if (capture is not null) Marshal.FinalReleaseComObject(capture);
        if (client is not null) Marshal.FinalReleaseComObject(client);
        if (device is not null) Marshal.FinalReleaseComObject(device);
        if (enumerator is not null) Marshal.FinalReleaseComObject(enumerator);
    }

    private readonly record struct WaveFormat(IntPtr RawPtr, ushort Channels, uint SampleRate, ushort BlockAlign, ushort BitsPerSample, bool IsFloat);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, in Guid audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultDuration, out long minDuration);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
    }
}
