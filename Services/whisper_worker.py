import json
import os
import sys
import threading
import time
import numpy as np
import sounddevice as sd
from faster_whisper import WhisperModel

MODEL_CACHE = os.environ.get(
    "SEARCHFLOW_WHISPER_CACHE",
    os.path.join(os.environ.get("LOCALAPPDATA", "."), "SearchFlow", "models", "whisper"),
)
SAMPLE_RATE = 16000
BLOCK_SIZE = 800  # 50 ms chunks
SILENCE_TIMEOUT_SEC = 0.85
MAX_RECORD_SEC = 10.0

DEFAULT_PROMPT = (
    "SearchFlow commands: Chrome, Edge, Firefox, Discord, Spotify, WhatsApp, Steam, "
    "Visual Studio Code, Obsidian, Terminal, DisplayFlow, SearchFlow, "
    "Google, YouTube, Timer, Note, Clipboard, Settings."
)


def load_initial_prompt():
    try:
        hints_path = os.path.join(
            os.environ.get("LOCALAPPDATA", "."), "SearchFlow", "voice_hints.json"
        )
        if os.path.isfile(hints_path):
            with open(hints_path, "r", encoding="utf-8") as f:
                data = json.load(f)
            phrases = data.get("phrases") or []
            if phrases:
                return DEFAULT_PROMPT + " " + ", ".join(str(p) for p in phrases[:40]) + "."
    except Exception:
        pass
    return DEFAULT_PROMPT


INITIAL_PROMPT = load_initial_prompt()

def emit(obj):
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()

def find_model_dir(requested_size):
    size = requested_size.lower().strip() if requested_size else "base"
    if size not in ("tiny", "base", "small"):
        size = "base"

    snap_root = os.path.join(MODEL_CACHE, f"models--Systran--faster-whisper-{size}", "snapshots")
    if os.path.isdir(snap_root):
        snaps = [os.path.join(snap_root, d) for d in os.listdir(snap_root)]
        snaps = [s for s in snaps if os.path.isdir(s)]
        if snaps:
            return snaps[0], True
    return size, False

def main():
    global MODEL_CACHE
    requested = sys.argv[1] if len(sys.argv) > 1 else "base"
    if len(sys.argv) > 2 and sys.argv[2].strip():
        MODEL_CACHE = sys.argv[2].strip()
    os.makedirs(MODEL_CACHE, exist_ok=True)
    model_path, is_local = find_model_dir(requested)
    try:
        if is_local:
            model = WhisperModel(model_path, device="cpu", compute_type="int8", local_files_only=True)
        else:
            model = WhisperModel(model_path, device="cpu", compute_type="int8", download_root=MODEL_CACHE)
    except Exception:
        model = WhisperModel("base", device="cpu", compute_type="int8", download_root=MODEL_CACHE)

    emit({"type": "ready", "model": requested})

    stop_event = threading.Event()
    rec_thread = None

    def record_and_transcribe():
        stop_event.clear()
        chunks = []
        started_speaking = False
        last_voice_time = time.monotonic()
        start_time = time.monotonic()
        noise_floor = 0.008
        last_level_emit = 0.0

        def callback(indata, frames, time_info, status):
            nonlocal started_speaking, last_voice_time, noise_floor, last_level_emit
            if stop_event.is_set():
                return
            mono = indata[:, 0].copy()
            chunks.append(mono)
            rms = float(np.sqrt(np.mean(mono ** 2)))
            now = time.monotonic()

            if not started_speaking and (now - start_time) < 0.35:
                noise_floor = max(0.004, (noise_floor * 0.7) + (rms * 0.3))

            threshold = max(0.015, noise_floor * 2.8)
            if rms >= threshold:
                started_speaking = True
                last_voice_time = now

            if now - last_level_emit >= 0.045:
                last_level_emit = now
                lvl = int(min(100, max(0, (rms / 0.10) * 100)))
                emit({"type": "level", "value": lvl})

        try:
            with sd.InputStream(samplerate=SAMPLE_RATE, channels=1, dtype="float32", blocksize=BLOCK_SIZE, callback=callback):
                while not stop_event.is_set():
                    time.sleep(0.05)
                    elapsed = time.monotonic() - start_time
                    silence = time.monotonic() - last_voice_time
                    if started_speaking and silence >= SILENCE_TIMEOUT_SEC:
                        break
                    if not started_speaking and elapsed >= 6.0:
                        break
                    if elapsed >= MAX_RECORD_SEC:
                        break
        except Exception as ex:
            emit({"type": "error", "message": str(ex)})
            emit({"type": "done"})
            return

        emit({"type": "level", "value": 0})
        if not started_speaking or not chunks:
            emit({"type": "done"})
            return

        audio = np.concatenate(chunks, axis=0)
        try:
            segments, _ = model.transcribe(
                audio,
                language="de",
                beam_size=1,
                vad_filter=True,
                initial_prompt=INITIAL_PROMPT,
            )
            text = " ".join(s.text.strip() for s in segments if s.text.strip()).strip()
            if text:
                emit({"type": "text", "text": text})
        except Exception as ex:
            emit({"type": "error", "message": str(ex)})
        emit({"type": "done"})

    for line in sys.stdin:
        cmd = line.strip().lower()
        if cmd == "start":
            if rec_thread is not None and rec_thread.is_alive():
                stop_event.set()
                rec_thread.join(timeout=1.0)
            rec_thread = threading.Thread(target=record_and_transcribe, daemon=True)
            rec_thread.start()
        elif cmd == "stop":
            stop_event.set()
        elif cmd == "exit":
            stop_event.set()
            break

if __name__ == "__main__":
    main()
