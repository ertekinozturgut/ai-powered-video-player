using System.Text.Json;
using VideoAtlas.Application;

namespace VideoAtlas.Web;

public static class ProviderProvisioning
{
    // Operator-only CLI, never an HTTP endpoint. Import secrets from protected stdin.
    public static async Task RunAsync(IServiceProvider services, bool useOllama = false, bool useLocalWhisper = false, bool useVisualAnalysis = false)
    {
        if (useLocalWhisper)
        {
            var local = services.GetRequiredService<IProviderAdministration>();
            var localState = await local.ReadAsync(CancellationToken.None);
            await local.SelectAsync(new("speech-local-whisper", localState.Selection.Chat, localState.Selection.Embedding,
                localState.Selection.Version, localState.Selection.SecondarySpeech, localState.Selection.Vision), "operator-cli", CancellationToken.None);
            Console.WriteLine("Local Whisper speech provider selected. Existing chat and embedding providers were preserved.");
            return;
        }
        if (useOllama)
        {
            var local = services.GetRequiredService<IProviderAdministration>();
            var localState = await local.ReadAsync(CancellationToken.None);
            await local.SelectAsync(new(localState.Selection.Speech, "chat-ollama", "embedding-ollama", localState.Selection.Version,
                localState.Selection.SecondarySpeech, "vision-qwen3-vl"), "operator-cli", CancellationToken.None);
            Console.WriteLine("Local Ollama chat, vision and embedding providers selected; existing speech routes were preserved.");
            return;
        }
        if (useVisualAnalysis)
        {
            var local = services.GetRequiredService<IProviderAdministration>();
            var current = await local.ReadAsync(CancellationToken.None);
            await local.SelectAsync(new(current.Selection.Speech, current.Selection.Chat, "embedding-ollama",
                current.Selection.Version, current.Selection.SecondarySpeech, "vision-qwen3-vl"), "operator-cli", CancellationToken.None);
            Console.WriteLine("Local Qwen3-VL and Ollama embedding selected; existing speech and chat routes were preserved.");
            return;
        }
        var input = await Console.In.ReadToEndAsync();
        if (input.Length > 20000) throw new InvalidOperationException("Provider input exceeds limit.");
        var admin = services.GetRequiredService<IProviderAdministration>();
        if (string.IsNullOrWhiteSpace(input))
        {
            var current = await admin.ReadAsync(CancellationToken.None);
            await admin.SelectAsync(new("speech-elevenlabs", "chat-openrouter", "embedding-openrouter", current.Selection.Version,
                current.Selection.SecondarySpeech, current.Selection.Vision), "operator-cli", CancellationToken.None);
            Console.WriteLine("Environment-backed providers selected. Live connectivity has NOT been verified.");
            return;
        }
        var keys = JsonSerializer.Deserialize<BootstrapKeys>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Expected provider credentials on stdin.");
        if (string.IsNullOrWhiteSpace(keys.OpenRouter) || string.IsNullOrWhiteSpace(keys.ElevenLabs))
            throw new InvalidOperationException("Both provider credentials are required.");
        foreach (var id in new[] { "speech-elevenlabs", "chat-openrouter", "embedding-openrouter" })
        {
            var p = (await admin.ReadAsync(CancellationToken.None)).Profiles.Single(p => p.Id == id);
            await admin.SaveAsync(new(p.Id, p.Endpoint, p.Model, p.Dimensions, id == "speech-elevenlabs" ? keys.ElevenLabs : keys.OpenRouter, false, p.Version), "operator-cli", CancellationToken.None);
        }
        var state = await admin.ReadAsync(CancellationToken.None);
        await admin.SelectAsync(new("speech-elevenlabs", "chat-openrouter", "embedding-openrouter", state.Selection.Version,
            state.Selection.SecondarySpeech, state.Selection.Vision), "operator-cli", CancellationToken.None);
        Console.WriteLine("Provider credentials encrypted and active routes selected. Live connectivity has NOT been verified.");
    }
    private sealed record BootstrapKeys(string OpenRouter, string ElevenLabs);
}
