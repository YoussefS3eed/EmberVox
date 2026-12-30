using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public sealed class WhisperModelManager
{
    private readonly HttpClient _httpClient;

    public string ModelsDirectory { get; }

    public WhisperModelManager(string? modelsDirectory = null, HttpClient? httpClient = null)
    {
        ModelsDirectory = modelsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EmberVox",
            "models");
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
    }

    public static IReadOnlyList<LocalModelInfo> CuratedCatalog { get; } =
    [
        new LocalModelInfo(
            Id: "base",
            DisplayName: "Whisper Base (Multilingual)",
            FileName: "ggml-base.bin",
            DownloadUrl: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin",
            ExpectedSizeBytes: 147_951_465,
            Description: "Fast & lightweight (~148 MB). Best for quick offline fallback on CPU."),
        new LocalModelInfo(
            Id: "small",
            DisplayName: "Whisper Small (Multilingual)",
            FileName: "ggml-small.bin",
            DownloadUrl: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin",
            ExpectedSizeBytes: 487_601_967,
            Description: "Balanced accuracy & speed (~488 MB). Solid offline Arabic + English."),
        new LocalModelInfo(
            Id: "large-v3-turbo-q5_0",
            DisplayName: "Whisper Large-v3-Turbo Q5",
            FileName: "ggml-large-v3-turbo-q5_0.bin",
            DownloadUrl: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
            ExpectedSizeBytes: 574_041_195,
            Description: "High accuracy quantized (~574 MB). Best offline Arabic dialect quality.")
    ];

    public IReadOnlyList<LocalModelInfo> ListModels()
    {
        Directory.CreateDirectory(ModelsDirectory);
        var list = new List<LocalModelInfo>(CuratedCatalog.Count);

        foreach (var model in CuratedCatalog)
        {
            var path = Path.Combine(ModelsDirectory, model.FileName);
            var exists = File.Exists(path);
            long actualSize = 0;
            if (exists)
            {
                actualSize = new FileInfo(path).Length;
                // Ignore tiny corrupt partial files
                if (actualSize < 1_000_000)
                    exists = false;
            }

            list.Add(model with
            {
                IsDownloaded = exists,
                LocalPath = exists ? path : null,
                ActualSizeBytes = actualSize
            });
        }

        return list;
    }

    public LocalModelInfo? GetDownloadedModel(string? preferredModelId = null)
    {
        var all = ListModels();
        if (!string.IsNullOrWhiteSpace(preferredModelId))
        {
            var exact = all.FirstOrDefault(m =>
                m.IsDownloaded &&
                (string.Equals(m.Id, preferredModelId, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(m.FileName, preferredModelId, StringComparison.OrdinalIgnoreCase)));
            if (exact is not null)
                return exact;
        }

        return all.FirstOrDefault(m => m.IsDownloaded);
    }

    public string GetModelPath(string modelId)
    {
        var model = CuratedCatalog.FirstOrDefault(m =>
                        string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.FileName, modelId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Unknown Whisper model id: {modelId}", nameof(modelId));

        return Path.Combine(ModelsDirectory, model.FileName);
    }

    public async Task<string> DownloadModelAsync(
        string modelId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var model = CuratedCatalog.FirstOrDefault(m =>
                        string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Unknown Whisper model id: {modelId}", nameof(modelId));

        Directory.CreateDirectory(ModelsDirectory);
        var finalPath = Path.Combine(ModelsDirectory, model.FileName);
        var tempPath = finalPath + ".part";

        try
        {
            using var response = await _httpClient.GetAsync(
                model.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? model.ExpectedSizeBytes;
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int bytesRead;
                while ((bytesRead = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    readTotal += bytesRead;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)readTotal / totalBytes, 0.0, 1.0));
                }
            }

            var downloadedSize = new FileInfo(tempPath).Length;
            if (downloadedSize < 1_000_000)
                throw new InvalidDataException($"Downloaded model file is unexpectedly small ({downloadedSize} bytes).");

            if (File.Exists(finalPath))
                File.Delete(finalPath);
            File.Move(tempPath, finalPath);

            progress?.Report(1.0);
            return finalPath;
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
            throw;
        }
    }

    public bool DeleteModel(string modelId)
    {
        var path = GetModelPath(modelId);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }
}
