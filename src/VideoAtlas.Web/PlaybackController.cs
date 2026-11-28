using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VideoAtlas.Application;
using VideoAtlas.Domain;
using VideoAtlas.Infrastructure;

namespace VideoAtlas.Web;

[ApiController]
public sealed class PlaybackController(VideoAccess access, IMediaStorage files, VideoChat chat, TimeProvider clock, IVideoIntelligence intelligence, AppDbContext db) : ControllerBase
{
    [Authorize, HttpGet("api/videos/{id:guid}/{asset}")]
    public async Task<IActionResult> OwnedAsset(Guid id, string asset, CancellationToken ct) =>
        Asset(await access.OwnedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct), asset);
    [Authorize, HttpGet("api/videos/{id:guid}/scenes")]
    public async Task<IActionResult> OwnedScenes(Guid id, CancellationToken ct)
    {
        var video = await access.OwnedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
        return Ok(await Scenes(video, ct));
    }
    [Authorize, HttpGet("api/videos/{id:guid}/scene/{sceneId:guid}")]
    public async Task<IActionResult> OwnedSceneFrame(Guid id, Guid sceneId, CancellationToken ct)
    {
        var video = await access.OwnedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
        return await SceneFrame(video, sceneId, ct);
    }
    [Authorize, HttpPost("api/videos/{id:guid}/chat"), RequestSizeLimit(65536), EnableRateLimiting("chat")]
    public async Task<IActionResult> OwnedChat(Guid id, ChatRequest request, CancellationToken ct) =>
        Ok(await chat.AskAsync(await access.OwnedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct), request, ct));

    // Public capabilities use tokens; restricted shares additionally require an allowed account.
    [AllowAnonymous, HttpGet("api/shared/{token}")]
    public async Task<IActionResult> SharedDetail(string token, CancellationToken ct)
    {
        var video = await access.SharedAsync(token, ct, User.FindFirstValue(ClaimTypes.NameIdentifier));
        return Ok(VideoMapping.Detail(video, clock.GetUtcNow()) with { IndexStatus = await intelligence.IndexStatusAsync(video, ct), AiConfigured = video.ShareChat && await intelligence.IsConfiguredAsync(ct),
            Presentation = video.Presentation, Segments = video.ShareTranscript ? video.Segments : [], Chapters = video.ShareChapters ? video.Chapters : [] });
    }
    [AllowAnonymous, HttpGet("api/shared/{token}/scenes")]
    public async Task<IActionResult> SharedScenes(string token, CancellationToken ct)
    {
        var video = await access.SharedAsync(token, ct, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (!video.ShareTranscript) return NotFound();
        return Ok(await Scenes(video, ct));
    }
    [AllowAnonymous, HttpGet("api/shared/{token}/scene/{sceneId:guid}")]
    public async Task<IActionResult> SharedSceneFrame(string token, Guid sceneId, CancellationToken ct)
    {
        var video = await access.SharedAsync(token, ct, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (!video.ShareTranscript) return NotFound();
        return await SceneFrame(video, sceneId, ct);
    }
    [AllowAnonymous, HttpGet("api/shared/{token}/{asset}")]
    public async Task<IActionResult> SharedAsset(string token, string asset, CancellationToken ct)
    {
        var v = await access.SharedAsync(token, ct, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (!v.ShareTranscript && asset is "subtitles.srt" or "subtitles.vtt") return NotFound();
        return Asset(v, asset);
    }
    // Public tokens do not use ambient authentication. Restricted shares validate CSRF explicitly.
    [AllowAnonymous, IgnoreAntiforgeryToken, HttpPost("api/shared/{token}/chat"), RequestSizeLimit(65536), EnableRateLimiting("chat")]
    public async Task<IActionResult> SharedChat(string token, ChatRequest request, CancellationToken ct)
    {
        var v = await access.SharedAsync(token, ct, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (!v.ShareChat) return StatusCode(403, new { title = "Bu paylaşımda sohbet kapalı." });
        if (v.ShareRequiresLogin)
        {
            try { await HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().ValidateRequestAsync(HttpContext); }
            catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { return BadRequest(new { title = "Güvenlik doğrulaması başarısız. Sayfayı yenileyin." }); }
        }
        return Ok(await chat.AskAsync(v, request, ct));
    }

    private IActionResult Asset(Video video, string asset)
    {
        if (asset is "subtitles.srt" or "subtitles.vtt")
        {
            VideoAccess.RequireReady(video);
            return File(Encoding.UTF8.GetBytes(Subtitles.Format(video.Segments, asset.EndsWith(".vtt", StringComparison.Ordinal), video.SpeakerNames)),
                asset == "subtitles.vtt" ? "text/vtt; charset=utf-8" : "application/x-subrip; charset=utf-8",
                asset == "subtitles.srt" ? "transcript.srt" : null);
        }
        if (!video.MediaReady || asset is not ("media" or "poster")) return NotFound();
        var path = files.PathFor(video.Id, asset == "media" ? "video.mp4" : "poster.jpg");
        return System.IO.File.Exists(path) ? PhysicalFile(path, asset == "media" ? "video/mp4" : "image/jpeg", enableRangeProcessing: true) : NotFound();
    }
    private async Task<IReadOnlyList<VideoSceneView>> Scenes(VideoAtlas.Domain.Video video, CancellationToken ct)
    {
        var assetBase = Request.Path.Value?.Split("/scenes", StringSplitOptions.None)[0] ?? $"/api/videos/{video.Id}";
        return (await db.VideoScenes.AsNoTracking().Where(s => s.VideoId == video.Id).OrderBy(s => s.SceneNumber).ToListAsync(ct))
        .Select(s => new VideoSceneView(s.Id, s.SceneNumber, s.Start, s.End, s.KeyframeSeconds,
            s.Description, s.OnScreenText, $"{Request.PathBase}{assetBase}/scene/{s.Id}"))
        .ToArray();
    }
    private async Task<IActionResult> SceneFrame(VideoAtlas.Domain.Video video, Guid sceneId, CancellationToken ct)
    {
        var scene = await db.VideoScenes.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sceneId && s.VideoId == video.Id, ct);
        if (scene is null) return NotFound();
        var path = files.PathFor(video.Id, scene.ImageFileName);
        return System.IO.File.Exists(path) ? PhysicalFile(path, "image/jpeg") : NotFound();
    }
}
