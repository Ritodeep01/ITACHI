using System.Runtime.InteropServices;
using Itachi.Core;
using SherpaOnnx;

namespace Itachi.Service;

/// <summary>
/// Optional local, zero-cost Voiceprint Lock powered by the already-installed sherpa-onnx speaker embedding engine.
/// Stores only a local float32 embedding vector in data\voiceprint.bin — never leaves this PC.
/// Opt-in: stays inactive until a speaker verification .onnx model is placed in models\speaker\ and voiceprint.bin is enrolled.
/// </summary>
public sealed class Voiceprint : IDisposable
{
    readonly object _gate = new();
    SpeakerEmbeddingExtractor? _extractor;
    float[]? _enrolled;

    public static string ModelDir => Path.Combine(Paths.Models, "speaker");
    public static string ProfilePath => Path.Combine(Paths.Data, "voiceprint.bin");

    public static string? FindModel()
    {
        if (!Directory.Exists(ModelDir)) return null;
        return Directory.EnumerateFiles(ModelDir, "*.onnx", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }

    public bool IsModelInstalled => FindModel() != null;
    public bool IsEnrolled => File.Exists(ProfilePath);
    public bool Active => IsModelInstalled && IsEnrolled;

    public string Status()
    {
        var model = FindModel();
        if (model == null)
            return $"Standby — no speaker .onnx model found in {ModelDir}. Drop a sherpa-onnx speaker verification model there to enable local Voiceprint Lock.";
        if (!IsEnrolled)
            return $"Model ready ({Path.GetFileName(model)}), not enrolled yet. Record ~15s of your voice to lock wake-word activation to you.";
        return $"Active ({Path.GetFileName(model)}, enrolled profile: {new FileInfo(ProfilePath).Length / 4} dims).";
    }

    SpeakerEmbeddingExtractor EnsureExtractor()
    {
        if (_extractor != null) return _extractor;
        var model = FindModel() ?? throw new InvalidOperationException($"No speaker model found in {ModelDir}.");
        var cfg = new SpeakerEmbeddingExtractorConfig
        {
            Model = model,
            NumThreads = 2,
            Debug = 0,
            Provider = "cpu",
        };
        _extractor = new SpeakerEmbeddingExtractor(cfg);
        return _extractor;
    }

    public float[] ComputeEmbedding(float[] pcm16k)
    {
        if (pcm16k.Length < 16000) throw new ArgumentException("Need at least 1 second of 16 kHz audio.");
        lock (_gate)
        {
            var ex = EnsureExtractor();
            using var stream = ex.CreateStream();
            stream.AcceptWaveform(16000, pcm16k);
            stream.InputFinished();
            if (!ex.IsReady(stream)) throw new InvalidOperationException("Audio clip was too short for speaker embedding extraction.");
            var vec = ex.Compute(stream);
            Normalize(vec);
            return vec;
        }
    }

    public void Enroll(float[] pcm16k)
    {
        var vec = ComputeEmbedding(pcm16k);
        lock (_gate)
        {
            var existing = LoadProfile();
            if (existing != null && existing.Length == vec.Length)
            {
                for (int i = 0; i < vec.Length; i++) vec[i] = (existing[i] + vec[i]) * 0.5f;
                Normalize(vec);
            }
            _enrolled = vec;
            var bytes = MemoryMarshal.AsBytes(vec.AsSpan()).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
            File.WriteAllBytes(ProfilePath, bytes);
        }
    }

    public (bool Match, float Score) Verify(float[] pcm16k, float threshold = 0.55f)
    {
        if (!Active) return (true, 1f);
        var target = _enrolled ?? LoadProfile();
        if (target == null) return (true, 1f);
        var probe = ComputeEmbedding(pcm16k);
        if (probe.Length != target.Length) return (true, 0f);
        var score = Cosine(target, probe);
        return (score >= threshold, score);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _enrolled = null;
            if (File.Exists(ProfilePath)) File.Delete(ProfilePath);
        }
    }

    float[]? LoadProfile()
    {
        if (!File.Exists(ProfilePath)) return null;
        var bytes = File.ReadAllBytes(ProfilePath);
        if (bytes.Length == 0 || bytes.Length % 4 != 0) return null;
        var arr = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        Normalize(arr);
        _enrolled = arr;
        return arr;
    }

    static void Normalize(float[] v)
    {
        double sum = 0;
        for (int i = 0; i < v.Length; i++) sum += (double)v[i] * v[i];
        var norm = (float)Math.Sqrt(sum);
        if (norm > 1e-6f)
            for (int i = 0; i < v.Length; i++) v[i] /= norm;
    }

    static float Cosine(float[] a, float[] b)
    {
        double dot = 0;
        for (int i = 0; i < a.Length; i++) dot += (double)a[i] * b[i];
        return (float)dot;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _extractor?.Dispose();
            _extractor = null;
        }
    }
}
