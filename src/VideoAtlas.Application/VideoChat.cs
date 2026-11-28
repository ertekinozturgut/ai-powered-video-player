using VideoAtlas.Domain;

namespace VideoAtlas.Application;

public sealed class VideoChat(IVideoIntelligence intelligence, ILibraryStore library, IAiUsageContext? usage = null)
{
    public async Task<ChatAnswer> AskAsync(Video video, ChatRequest request, CancellationToken ct)
    {
        VideoAccess.RequireReady(video);
        usage?.SetVideo(video); usage?.SetOperation("chat");
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 2000 ||
            request.Action is not ("question" or "summary" or "highlights" or "chapters" or "decisions" or "actions" or "section") ||
            request.History?.Count > 10 || request.History?.Any(h => h is null || h.Content is null || h.Content.Length > 4000 || h.Role is not ("user" or "assistant")) == true)
            throw new AppException(400, "invalid_question", "Soruyu 1–2000 karakter arasında yazın.");
        if (request.Action == "section" && (request.Start is not { } start || request.End is not { } end ||
            !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > video.Duration + 1))
            throw new AppException(400, "invalid_section", "Açıklanacak bölüm video süresi içinde olmalıdır.");
        if (!await library.ReserveChatAsync(video.Id, 200, ct))
            throw new AppException(429, "chat_quota", "Bu videonun günlük 200 soru sınırına ulaşıldı.");
        if (request.Action == "chapters") return ChapterList(video, await intelligence.SceneEvidenceAsync(video.Id, ct));
        if (!await intelligence.IsConfiguredAsync(ct))
        {
            var savedFrames = await intelligence.SceneEvidenceAsync(video.Id, ct);
            return request.Action == "summary" ? SummaryFromLibrary(video, request, savedFrames) : Warn(video, Extract(video, request, savedFrames));
        }
        IReadOnlyList<TranscriptSegment> context;
        if (request.Action == "section")
        {
            var selectedRange = await intelligence.EvidenceAsync(video, request, ct);
            context = selectedRange.Where(s => s.Start < request.End && s.End > request.Start).ToArray();
        }
        else if (request.Action is "summary" or "highlights" or "decisions" or "actions")
        {
            var visual = await intelligence.EvidenceAsync(video, request, ct);
            context = Overview(video).Concat(visual.Where(s => s.Source is "visual" or "ocr")).DistinctBy(s => s.Id).ToArray();
        }
        else context = await intelligence.EvidenceAsync(video, request, ct);
        var answer = await intelligence.AnswerAsync(context, request, video.Context, ct);
        var sources = context.ToDictionary(s => s.Id);
        var frames = video.MediaKind == "video" ? await intelligence.SceneEvidenceAsync(video.Id, ct) : [];
        Citation[] ClaimSources(string claim, IReadOnlyList<int> ids)
        {
            var cited = ids.Distinct().Select(id => sources[id]).ToArray();
            var frame = cited.FirstOrDefault(s => s.SceneId.HasValue);
            if (frame is null && frames.Count > 0)
            {
                var terms = TranscriptSearch.Tokens(claim);
                frame = frames.Where(f => cited.Any(s =>
                        Math.Max(Math.Max(f.Start, s.Start), request.Start ?? 0) <
                        Math.Min(Math.Min(f.End, s.End), request.End ?? double.MaxValue)))
                    .Select(f => (Frame: f, Score: TranscriptSearch.Tokens(f.Text).Count(w => w.Length >= 3 && terms.Contains(w))))
                    .Where(m => m.Score >= 2).OrderByDescending(m => m.Score)
                    .Select(m => m.Frame).FirstOrDefault();
            }
            // Reserve space for a supported frame even when the model lists speech first.
            return (frame is null ? cited.AsEnumerable() : cited.Prepend(frame))
                .DistinctBy(s => s.Id).Take(8).Select(Cite).ToArray();
        }
        if (answer.Claims is not null)
        {
            var claims = answer.Claims.Where(c => !string.IsNullOrWhiteSpace(c.Text) && c.Text.Length <= 4000 &&
                    c.SegmentIds.Count > 0 && c.SegmentIds.All(sources.ContainsKey))
                .Take(8).Select(c => new GroundedClaim(c.Text, ClaimSources(c.Text, c.SegmentIds))).ToArray();
            if (claims.Length > 0) return WithScreenExcerpt(video, request, claims, frames, answer.Uncertainty);
        }
        else if (!string.IsNullOrWhiteSpace(answer.Answer) && answer.SegmentIds.Count > 0 && answer.SegmentIds.All(sources.ContainsKey))
        {
            var citations = ClaimSources(answer.Answer, answer.SegmentIds);
            if (request.Action is "summary" or "section" or "highlights")
                return WithScreenExcerpt(video, request, [new(answer.Answer, citations)], frames, answer.Uncertainty);
            return Warn(video, new(answer.Answer, citations, "ai", Warning: answer.Uncertainty));
        }
        if (request.Action == "summary") return SummaryFromLibrary(video, request, frames);
        return new("Bu soruyu yanıtlamak için yeterli kaynak doğrulanamadı.", [], "ai", TranscriptVersion: video.TranscriptVersion);
    }

    private static ChatAnswer SummaryFromLibrary(Video video, ChatRequest request, IReadOnlyList<TranscriptSegment> frames)
    {
        var chapters = video.Chapters.Select((chapter, index) => new GroundedClaim(
            $"{chapter.Title} — {chapter.Summary}", ChapterSources(video, chapter, index, frames))).ToArray();
        if (chapters.Length > 0) return WithScreenExcerpt(video, request, AcrossTimeline(chapters), frames, null, "chapter-summary");

        var excerpts = video.Segments.Select(s => new GroundedClaim(s.Text, [Cite(s)])).ToArray();
        if (excerpts.Length > 0) return WithScreenExcerpt(video, request, AcrossTimeline(excerpts), frames, null, "extractive");
        return new("Özet için kayıtlı bölüm veya konuşma bulunamadı.", [], "extractive", TranscriptVersion: video.TranscriptVersion);
    }

    private static GroundedClaim[] AcrossTimeline(GroundedClaim[] items) =>
        items.Length <= 8 ? items : Enumerable.Range(0, 8).Select(i => items[(int)((long)i * (items.Length - 1) / 7)]).ToArray();

    private static ChatAnswer WithScreenExcerpt(Video video, ChatRequest request, GroundedClaim[] claims,
        IReadOnlyList<TranscriptSegment> frames, string? warning, string mode = "ai")
    {
        if (request.Action is not ("summary" or "highlights" or "section") || frames.Count == 0 ||
            claims.Any(c => c.Citations.Any(s => s.SceneId.HasValue)))
            return WithClaims(video, claims, mode, warning);

        // A slide can add a distinct, directly sourced observation even if the spoken summary paraphrases it.
        var terms = TranscriptSearch.Tokens(string.Join(' ', claims.Select(c => c.Text)));
        var frame = frames.Where(f => f.SceneId.HasValue && (request.Action != "section" ||
                (f.Start < request.End && f.End > request.Start)))
            .Select(f => (Frame: f, Words: TranscriptSearch.Tokens(f.Text)))
            .Where(m => m.Words.Count >= 3)
            .OrderByDescending(m => m.Words.Count(terms.Contains))
            .ThenByDescending(m => m.Frame.Source == "ocr")
            .ThenBy(m => m.Frame.Start).Select(m => m.Frame).FirstOrDefault();
        if (frame is null) return WithClaims(video, claims, mode, warning);

        var en = video.Context.Language == "en";
        var label = frame.Source == "ocr" ? (en ? "On the slide" : "Slaytta yazanlar") :
            (en ? "Scene description" : "Sahne açıklaması");
        var excerpt = frame.Text.Trim();
        if (excerpt.Length > 260) excerpt = excerpt[..260].TrimEnd() + "…";
        var observation = new GroundedClaim($"{label} · “{excerpt}”", [Cite(frame)]);
        return WithClaims(video, [.. claims, observation], mode, warning);
    }

    private static ChatAnswer WithClaims(Video video, GroundedClaim[] claims, string mode, string? warning = null) =>
        Warn(video, new(string.Join("\n\n", claims.Select(c => c.Text)),
            claims.SelectMany(c => c.Citations).DistinctBy(c => c.SegmentId).ToArray(), mode, Warning: warning, Claims: claims));

    private static ChatAnswer Warn(Video video, ChatAnswer answer) => answer with
    {
        TranscriptVersion = video.TranscriptVersion,
        Warning = string.Join(" ", new[] { answer.Warning, video.TranscriptIssues.Any(i => i.Status == "pending" && answer.Citations.Any(c => c.SegmentId == i.SegmentId))
            ? "Bu cevabın kaynaklarında incelenmesi gereken transkript bölümleri var. İlgili sesi dinleyerek doğrulayın." : null }.Where(s => !string.IsNullOrWhiteSpace(s)))
    };
    private static IReadOnlyList<TranscriptSegment> Overview(Video video)
    {
        if (video.Segments.Sum(s => s.Text.Length) <= 48000) return video.Segments;
        // Give every temporal region a budget; early sections cannot consume the whole context.
        var groups = video.Segments.GroupBy(s => (int)(s.Start / Math.Max(1, video.Duration / 24))).ToArray();
        var result = new List<TranscriptSegment>();
        foreach (var group in groups)
        {
            var used = 0;
            foreach (var segment in group)
                if (used + segment.Text.Length <= 48000 / groups.Length) { result.Add(segment); used += segment.Text.Length; }
        }
        return result.OrderBy(s => s.Start).ToArray();
    }
    private static Citation Cite(TranscriptSegment s) => new(s.Id, s.Start, s.End, s.Text, s.Source, s.SceneId);
    private static Citation[] ChapterSources(Video video, Chapter chapter, int index, IReadOnlyList<TranscriptSegment> frames)
    {
        var terms = TranscriptSearch.Tokens(chapter.Title + " " + chapter.Summary);
        var matches = video.Segments.Concat(frames)
            .Where(s => s.Start < chapter.End && s.End > chapter.Start)
            .Select(s => (Segment: s, Score: TranscriptSearch.Tokens(s.Text).Count(terms.Contains)))
            .OrderByDescending(m => m.Score).ThenBy(m => m.Segment.Start).ToArray();
        var frame = matches.FirstOrDefault(m => m.Segment.SceneId.HasValue && m.Score >= 2).Segment;
        var speech = matches.FirstOrDefault(m => !m.Segment.SceneId.HasValue && m.Score > 0).Segment;
        var citations = new[] { frame, speech }.OfType<TranscriptSegment>().Select(Cite).ToArray();
        return citations.Length > 0 ? citations : [new(-1 - index, chapter.Start, chapter.End, chapter.Summary, "chapter")];
    }
    private static ChatAnswer ChapterList(Video video, IReadOnlyList<TranscriptSegment> frames)
    {
        if (video.Chapters.Count == 0) return new("Bu video için henüz konu başlığı oluşturulmadı.", [], "extractive", TranscriptVersion: video.TranscriptVersion);
        var claims = video.Chapters.Select((c, i) => new GroundedClaim(
            $"{i + 1}. [{Time(c.Start)}] {c.Title} — {c.Summary}", ChapterSources(video, c, i, frames))).ToArray();
        return WithClaims(video, claims, "extractive");
    }
    private static string Time(double seconds) => $"{(int)seconds / 60:00}:{(int)seconds % 60:00}";
    private static ChatAnswer Extract(Video video, ChatRequest request, IReadOnlyList<TranscriptSegment> frames)
    {
        var segments = video.Segments.Concat(frames).Where(s => request.Action != "section" || (s.Start < request.End && s.End > request.Start)).ToArray();
        var matches = TranscriptSearch.Retrieve(segments, request.Question).Take(4).ToArray();
        return matches.Length == 0
            ? new("Bu sözcüklerle eşleşen bir kaynak bulamadım. Videoda geçen farklı sözcükler deneyin. AI bağlantısı yapılandırılmadığı için yalnızca alıntı araması yapılır.", [], "extractive")
            : new("İlgili kaynaklardan alıntılar:\n\n" + string.Join("\n\n", matches.Select(s => s.Text)), matches.Select(Cite).ToArray(), "extractive");
    }
}
