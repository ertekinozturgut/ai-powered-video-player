using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VideoAtlas.Application;
using VideoAtlas.Domain;

namespace VideoAtlas.Infrastructure;

public sealed class VideoSceneEntity
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public int SceneNumber { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public double KeyframeSeconds { get; set; }
    public string ImageFileName { get; set; } = "";
    [SensitiveData] public string Description { get; set; } = "";
    [SensitiveData] public string OnScreenText { get; set; } = "";
    public string VisionModel { get; set; } = "";
}

public sealed class MultimodalEvidenceEntity
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public Guid? SceneId { get; set; }
    public string Modality { get; set; } = "text";
    public double Start { get; set; }
    public double End { get; set; }
    [SensitiveData] public string Content { get; set; } = "";
    public string EmbeddingJson { get; set; } = "[]";
    public string EmbeddingModel { get; set; } = "";
}

public sealed record VideoSceneView(Guid Id, int SceneNumber, double Start, double End,
    double KeyframeSeconds, string Description, string OnScreenText, string FrameUrl);

public sealed class MultimodalRagIndex(AppDbContext db, IMediaStorage files, MediaProcessor media,
    IAiProviderFactory providers)
{
    private const int VisualIdBase = 1_000_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Fingerprint(ProviderConnection connection) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('|', "frame-evidence-v2", connection.Kind, connection.Endpoint, connection.Model, connection.Dimensions))));

    internal Task<IReadOnlyList<(int Number, double Start, double End)>> DetectAsync(Video video, CancellationToken ct) =>
        DetectScenesAsync(files.PathFor(video.Id, "video.mp4"), video.Duration, ct);

    public async Task BuildAsync(Video video, CancellationToken ct,
        IReadOnlyList<(int Number, double Start, double End)>? detected = null)
    {
        var vision = video.MediaKind == "video" ? await providers.VisionAsync(ct) : null;
        var embedding = await providers.EmbeddingAsync(ct);
        if (video.MediaKind == "video" && vision is not null)
        {
            var previousScenes = await db.VideoScenes.AsNoTracking().Where(s => s.VideoId == video.Id).ToListAsync(ct);
            var scenes = detected ?? await DetectAsync(video, ct);
            var prepared = new List<VideoSceneEntity>();
            var sceneCount = Math.Min(scenes.Count, 400);
            foreach (var (number, start, end) in scenes.Take(sceneCount))
            {
                ct.ThrowIfCancellationRequested();
                var midpoint = (start + end) / 2;
                var spokenMidpoints = video.Segments.Where(s => s.Start < end && s.End > start)
                    .Select(s => (Math.Max(start, s.Start) + Math.Min(end, s.End)) / 2);
                var middle = Math.Clamp(spokenMidpoints.OrderBy(t => Math.Abs(t - midpoint)).DefaultIfEmpty(midpoint).First(),
                    0, Math.Max(0, video.Duration - .1));
                var filename = $"scene-{number:0000}-{Guid.NewGuid():N}.jpg";
                var image = await media.FrameAsync(video.Id, middle, filename, ct);
                video.Report($"Görsel sahne {number}/{sceneCount} yerel VLM ile analiz ediliyor", 94 + (int)(4d * number / Math.Max(1, sceneCount)));
                await db.SaveChangesAsync(ct);
                var prompt = $"Describe only visible, relevant facts in this video frame. Do not infer audio or intent. Put verbatim legible words only in onScreenText. Put visual observations only in description. Keep concise. Return JSON: {{\"description\":\"...\",\"onScreenText\":\"...\"}}. Scene time: {start:F1}-{end:F1} seconds.";
                var raw = await vision.Adapter.DescribeFrameAsync(vision.Connection, image, prompt, ct);
                var (description, onScreenText) = ParseDescription(raw);
                var scene = new VideoSceneEntity { Id = Guid.NewGuid(), VideoId = video.Id, SceneNumber = number,
                    Start = start, End = end, KeyframeSeconds = middle, ImageFileName = filename,
                    Description = description, OnScreenText = onScreenText, VisionModel = vision.Connection.Model };
                prepared.Add(scene);
            }
            var rows = await EmbedRowsAsync(video, prepared, embedding, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.VideoScenes.RemoveRange(db.VideoScenes.Where(s => s.VideoId == video.Id));
            await db.SaveChangesAsync(ct);
            db.VideoScenes.AddRange(prepared);
            await db.SaveChangesAsync(ct);

            await ReplaceIndexRowsAsync(video.Id, rows, ct);
            await transaction.CommitAsync(ct);
            foreach (var old in previousScenes)
            {
                var oldPath = files.PathFor(video.Id, old.ImageFileName);
                if (File.Exists(oldPath)) File.Delete(oldPath);
            }
        }
        else if (embedding is not null)
        {
            await ReindexAsync(video, ct);
        }
    }

    public async Task<IReadOnlyList<TranscriptSegment>> RetrieveAsync(Video video, ChatRequest request,
        IReadOnlyList<TranscriptSegment> fallback, CancellationToken ct)
    {
        var speech = FilterRange(video.Segments, request);
        var scenes = FilterRange(await SceneEvidenceAsync(video.Id, ct), request);
        if (request.Action == "section" && speech.Count + scenes.Count <= 36)
            return speech.Concat(scenes).OrderBy(s => s.Start).ToArray();
        if (request.Action == "section")
            return PairEvidence(Sample(speech, 12).Concat(Sample(scenes, 8)), speech, scenes);

        var route = await providers.EmbeddingAsync(ct);
        IReadOnlyList<TranscriptSegment> WithoutVectors()
        {
            var pool = fallback.Concat(scenes).ToArray();
            var matches = TranscriptSearch.Retrieve(pool, request.Question);
            return PairEvidence(matches.Take(16).Concat(Sample(scenes, 6)).Concat(Sample(fallback, 8)), speech, scenes);
        }
        if (route is null) return WithoutVectors();
        var rows = await db.MultimodalEvidence.AsNoTracking().Where(e => e.VideoId == video.Id)
            .OrderBy(e => e.Start).ToListAsync(ct);
        if (rows.Count == 0 || rows.Any(r => r.EmbeddingModel != Fingerprint(route.Connection))) return WithoutVectors();
        var queryText = string.Join(' ', (request.History ?? []).Where(h => h.Role == "user").TakeLast(2).Select(h => h.Content)) + " " + request.Question;
        var query = (await route.Adapter.EmbedAsync(route.Connection, [queryText], ct))[0];
        var ranked = rows.Select(row => (Row: row, Score: TranscriptIndex.Cosine(query, JsonSerializer.Deserialize<float[]>(row.EmbeddingJson, Json)!)));
        var selected = request.Action switch
        {
            "summary" or "highlights" or "decisions" or "actions" => SelectOverviewEvidence(ranked),
            _ => ranked.OrderByDescending(x => x.Score).Take(12).Select(x => x.Row).ToArray()
        };
        var anchors = new List<TranscriptSegment>();
        foreach (var row in selected)
        {
            if (row.SceneId.HasValue)
                anchors.AddRange(scenes.Where(s => s.Start == row.Start && s.End == row.End && s.Source == row.Modality));
            else
            {
                var group = speech.Where(s => s.Start < row.End && s.End > row.Start).ToArray();
                var matches = TranscriptSearch.Retrieve(group, request.Question);
                anchors.AddRange(matches.Count > 0 ? matches.Take(2) : Sample(group, 2));
            }
        }
        return PairEvidence(anchors, speech, scenes);
    }

    private static IEnumerable<TranscriptSegment> Sample(IReadOnlyList<TranscriptSegment> items, int count)
    {
        if (items.Count <= count) return items;
        return Enumerable.Range(0, count).Select(i => items[(int)((long)i * (items.Count - 1) / (count - 1))]);
    }

    private static IReadOnlyList<TranscriptSegment> PairEvidence(IEnumerable<TranscriptSegment> anchors,
        IReadOnlyList<TranscriptSegment> speech, IReadOnlyList<TranscriptSegment> scenes)
    {
        var result = new Dictionary<int, TranscriptSegment>();
        foreach (var anchor in anchors.DistinctBy(s => s.Id))
        {
            if (result.Count >= 36) break;
            result.TryAdd(anchor.Id, anchor);
            if (anchor.Source != "transcript")
                foreach (var sibling in scenes.Where(s => s.Start == anchor.Start && s.End == anchor.End))
                    result.TryAdd(sibling.Id, sibling);
            var other = anchor.Source == "transcript" ? scenes : speech;
            var partner = other.Where(s => s.Start < anchor.End && s.End > anchor.Start)
                .MaxBy(s => Math.Min(s.End, anchor.End) - Math.Max(s.Start, anchor.Start));
            if (partner is not null)
            {
                result.TryAdd(partner.Id, partner);
                if (anchor.Source == "transcript")
                    foreach (var sibling in scenes.Where(s => s.Start == partner.Start && s.End == partner.End))
                        result.TryAdd(sibling.Id, sibling);
            }
        }
        return result.Values.OrderBy(s => s.Start).ToArray();
    }

    public async Task<IReadOnlyList<TranscriptSegment>> SceneEvidenceAsync(Guid videoId, CancellationToken ct) =>
        (await ListScenesAsync(videoId, ct)).SelectMany(FrameSources).ToArray();

    private static IEnumerable<TranscriptSegment> FrameSources(VideoSceneEntity scene)
    {
        if (!string.IsNullOrWhiteSpace(scene.Description))
            yield return new(VisualIdBase + scene.SceneNumber, scene.Start, scene.End, scene.Description, Source: "visual", SceneId: scene.Id);
        if (!string.IsNullOrWhiteSpace(scene.OnScreenText))
            yield return new(2 * VisualIdBase + scene.SceneNumber, scene.Start, scene.End, scene.OnScreenText, Source: "ocr", SceneId: scene.Id);
    }

    private static MultimodalEvidenceEntity[] SelectOverviewEvidence(
        IEnumerable<(MultimodalEvidenceEntity Row, double Score)> ranked)
    {
        var items = ranked.ToArray();
        var text = items.Where(x => x.Row.Modality == "text").OrderByDescending(x => x.Score).Take(12).Select(x => x.Row);
        var visual = items.Where(x => x.Row.SceneId.HasValue).OrderByDescending(x => x.Score).Take(12).Select(x => x.Row).ToList();
        var scenes = items.Where(x => x.Row.SceneId.HasValue).OrderBy(x => x.Row.Start).ToArray();
        if (scenes.Length > 0)
        {
            // Reserve one scene from each time bucket so general summaries see the whole video.
            var start = scenes[0].Row.Start; var end = scenes[^1].Row.End;
            for (var bucket = 0; bucket < 8; bucket++)
            {
                var lower = start + (end - start) * bucket / 8d;
                var upper = start + (end - start) * (bucket + 1) / 8d;
                var representative = scenes.FirstOrDefault(x => x.Row.Start >= lower && (bucket == 7 || x.Row.Start < upper));
                if (representative.Row is not null) visual.Add(representative.Row);
            }
        }
        return text.Concat(visual).DistinctBy(x => x.Id).ToArray();
    }

    private static IReadOnlyList<TranscriptSegment> FilterRange(IReadOnlyList<TranscriptSegment> source, ChatRequest request) =>
        request.Action == "section" ? source.Where(s => s.Start < request.End && s.End > request.Start).ToArray() : source;

    public Task<List<VideoSceneEntity>> ListScenesAsync(Guid videoId, CancellationToken ct) =>
        db.VideoScenes.AsNoTracking().Where(s => s.VideoId == videoId).OrderBy(s => s.SceneNumber).ToListAsync(ct);

    public Task<bool> HasScenesAsync(Guid videoId, CancellationToken ct) =>
        db.VideoScenes.AnyAsync(scene => scene.VideoId == videoId, ct);

    public Task<bool> HasIndexAsync(Guid videoId, CancellationToken ct) =>
        db.MultimodalEvidence.AsNoTracking().AnyAsync(e => e.VideoId == videoId, ct);

    private static async Task<List<MultimodalEvidenceEntity>> EmbedRowsAsync(Video video, IReadOnlyList<VideoSceneEntity> scenes,
        ProviderBinding<IEmbeddingAdapter>? route, CancellationToken ct)
    {
        if (route is null) return [];
        var rows = new List<MultimodalEvidenceEntity>();
        foreach (var segment in video.Segments)
            rows.Add(new() { Id = Guid.NewGuid(), VideoId = video.Id, Modality = "text", Start = segment.Start,
                End = segment.End, Content = segment.Text });
        foreach (var scene in scenes)
            foreach (var source in FrameSources(scene))
                rows.Add(new() { Id = Guid.NewGuid(), VideoId = video.Id, SceneId = scene.Id,
                    Modality = source.Source, Start = scene.Start, End = scene.End, Content = source.Text });
        var model = Fingerprint(route.Connection);
        foreach (var batch in rows.Chunk(48))
        {
            var vectors = await route.Adapter.EmbedAsync(route.Connection, batch.Select(x => x.Content).ToArray(), ct);
            foreach (var (row, i) in batch.Select((x, i) => (x, i))) { row.EmbeddingJson = JsonSerializer.Serialize(vectors[i]); row.EmbeddingModel = model; }
        }
        return rows;
    }

    public async Task ReindexAsync(Video video, CancellationToken ct)
    {
        var scenes = await ListScenesAsync(video.Id, ct);
        var rows = await EmbedRowsAsync(video, scenes, await providers.EmbeddingAsync(ct), ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ReplaceIndexRowsAsync(video.Id, rows, ct);
        await transaction.CommitAsync(ct);
    }
    private async Task ReplaceIndexRowsAsync(Guid videoId, IEnumerable<MultimodalEvidenceEntity> rows, CancellationToken ct)
    {
        await db.MultimodalEvidence.Where(e => e.VideoId == videoId).ExecuteDeleteAsync(ct);
        db.MultimodalEvidence.AddRange(rows); await db.SaveChangesAsync(ct);
    }
    private static (string Description, string OnScreenText) ParseDescription(string raw)
    {
        try
        {
            using var json = JsonDocument.Parse(raw);
            var root = json.RootElement;
            var description = root.GetProperty("description").GetString()?.Trim() ?? "";
            var onScreen = root.TryGetProperty("onScreenText", out var text) ? text.GetString()?.Trim() ?? "" : "";
            if (description.Length is 0 or > 4000 || onScreen.Length > 2500) throw new JsonException();
            return (description, onScreen);
        }
        catch (JsonException) { throw new AiException("ai_invalid_response"); }
    }
    private static async Task<IReadOnlyList<(int Number, double Start, double End)>> DetectScenesAsync(string videoPath, double duration, CancellationToken ct)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "local_scene_detection.py");
        if (!File.Exists(script)) throw new AppException(503, "scene_detector_missing", "PySceneDetect betiği bulunamadı. Uygulamayı yeniden yayımlayın.");
        var python = Environment.GetEnvironmentVariable("PYTHON_EXECUTABLE");
        if (string.IsNullOrWhiteSpace(python)) python = "python";
        var start = new ProcessStartInfo(python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(script); start.ArgumentList.Add(videoPath); start.ArgumentList.Add(duration.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start) ?? throw new AiException("ai_unavailable");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token); var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); await error; var result = await output;
            if (process.ExitCode != 0) throw new AppException(503, "scene_detector_unavailable", "PySceneDetect çalışmadı. requirements-local-whisper.txt bağımlılıklarını kurun.");
            var items = JsonSerializer.Deserialize<List<SceneWindow>>(result, Json) ?? [];
            return items.Select(x => (x.Number, x.Start, x.End)).ToArray();
        }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
    }
    private sealed record SceneWindow(int Number, double Start, double End);
}
