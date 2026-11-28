import json
import sys
import subprocess

from scenedetect import AdaptiveDetector, SceneManager, open_video


def cut_times(source, boundaries):
    """Resolve detector frame indices against decoded presentation timestamps (also for VFR)."""
    wanted = set(boundaries)
    times = {}
    command = ["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_frames",
               "-show_entries", "frame=best_effort_timestamp_time", "-of", "compact=p=0:nk=0", source]
    with subprocess.Popen(command, stdout=subprocess.PIPE, text=True, encoding="utf-8") as probe:
        index = 0
        for record in probe.stdout:
            if not record.startswith("best_effort_timestamp_time="):
                continue
            value = record.split("=", 1)[1].split("|", 1)[0].strip()
            if index in wanted and value != "N/A":
                times[index] = float(value)
            index += 1
        if probe.wait() != 0:
            raise ValueError("Cannot read frame timestamps")
    return times


def main() -> None:
    source = sys.argv[1]
    duration = float(sys.argv[2])
    video = open_video(source)
    manager = SceneManager()
    # Adaptive detection dampens false cuts from rapid camera motion.
    manager.add_detector(AdaptiveDetector(min_scene_len=15, adaptive_threshold=3.0))
    manager.detect_scenes(video, show_progress=False)
    found = manager.get_scene_list()
    scenes = []
    if found:
        times = cut_times(source, [boundary.get_frames() for pair in found[:400] for boundary in pair])
        for number, (start, end) in enumerate(found[:400], start=1):
            first = max(0.0, min(duration, times.get(start.get_frames(), start.get_seconds())))
            last = max(first, min(duration, times.get(end.get_frames(), duration if end == found[-1][1] else end.get_seconds())))
            if last - first >= 0.25:
                scenes.append({"number": number, "start": first, "end": last})
    if not scenes and duration > 0:
        scenes.append({"number": 1, "start": 0.0, "end": duration})
    print(json.dumps(scenes, separators=(",", ":")))


if __name__ == "__main__":
    main()
