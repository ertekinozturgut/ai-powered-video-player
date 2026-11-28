"""Decode only voiced regions, preserving offsets on the original mono timeline."""
import bisect
import json
import subprocess
import sys
import wave
from pathlib import Path

import numpy as np
from faster_whisper.audio import decode_audio
from faster_whisper.vad import get_speech_timestamps


def phrases(words, origin, cuts):
    group = []
    for word in words:
        scene = bisect.bisect_right(cuts, origin + (word["start"] + word["end"]) / 2)
        if group and (scene != previous_scene or word["start"] - group[-1]["end"] >= .55
                      or word["end"] - group[0]["start"] > 6):
            yield previous_scene, group
            group = []
        previous_scene = scene
        group.append(word)
        if word["word"].rstrip().endswith((".", "!", "?", "…")):
            yield previous_scene, group
            group = []
    if group:
        yield previous_scene, group


def main():
    source, executable, model, language = sys.argv[1:5]
    cuts = json.loads(sys.argv[5]) if len(sys.argv) > 5 else []
    rate = 16000
    audio = decode_audio(source, sampling_rate=rate)
    spans = get_speech_timestamps(audio, threshold=0.4, min_speech_duration_ms=130,
                                 min_silence_duration_ms=700, speech_pad_ms=320,
                                 max_speech_duration_s=28)
    results = []
    for pos in range(0, len(spans), 64):
        clips = []
        for i, span in enumerate(spans[pos:pos + 64], pos):
            path = Path(f"voice-{i}.wav")
            samples = audio[span["start"]:span["end"]]
            with wave.open(str(path), "wb") as wav:
                wav.setparams((1, 2, rate, 0, "NONE", ""))
                wav.writeframes((np.clip(samples, -1, 1) * 32767).astype("<i2").tobytes())
            clips.append(path)
        args = [executable, *map(str, clips), "--model", model, "--output_format", "json",
                "--word_timestamps", "True", "--condition_on_previous_text", "False",
                "--verbose", "False", "--temperature", "0"]
        if language != "auto":
            args.extend(["--language", language])
        subprocess.run(args, check=True)
        for path, span in zip(clips, spans[pos:pos + 64]):
            origin, limit = span["start"] / rate, span["end"] / rate
            for line in json.loads(path.with_suffix(".json").read_text(encoding="utf-8"))["segments"]:
                words = line.get("words") or []
                if not words or (line.get("no_speech_prob", 0) > .6 and line.get("avg_logprob", 0) < -1):
                    continue
                for scene, phrase in phrases(words, origin, cuts):
                    start = max(origin, origin + phrase[0]["start"])
                    end = min(limit, origin + phrase[-1]["end"])
                    if scene:
                        start = max(start, cuts[scene - 1])
                    if scene < len(cuts):
                        end = min(end, cuts[scene])
                    text = "".join(word["word"] for word in phrase).strip()
                    if end > start and text:
                        results.append(dict(Start=start, End=end, Text=text))
            path.unlink()
    Path("speech.json").write_text(json.dumps(results), encoding="utf-8")


if __name__ == "__main__":
    main()
