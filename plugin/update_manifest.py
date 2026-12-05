#!/usr/bin/env python3
"""Adds a release to the Jellyfin plugin repository manifest (manifest.json at the repo root).

usage: update_manifest.py <zip> <version> <source_url> [changelog]
Jellyfin reads this file from any URL you add under Dashboard -> Plugins -> Repositories.
"""
import datetime
import hashlib
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MANIFEST = ROOT / "manifest.json"
META = {
    "guid": "60283c3a-d08a-4727-a447-9180bc754b4a",
    "name": "Voice Narrator",
    "overview": "Mood-matched spoken intros for movies and series, played as theme music",
    "description": "On a schedule, narrates each movie and series (tagline, title, genres, director, cast, plot, "
                   "ratings) with Gemini, ElevenLabs, Typecast or any OpenAI-compatible TTS, mixes it over the "
                   "existing theme song, and saves it as theme music so Moonfin and other clients play it.",
    "owner": "am2222",
    "category": "Metadata",
    "imageUrl": "",
}
TARGET_ABI = "12.4.0.0"


def main():
    zip_path, version, source_url = sys.argv[1:4]
    changelog = sys.argv[4] if len(sys.argv) > 4 else f"Version {version}"
    checksum = hashlib.md5(Path(zip_path).read_bytes()).hexdigest()
    repo = json.loads(MANIFEST.read_text()) if MANIFEST.exists() else [dict(META, versions=[])]
    plugin = next(p for p in repo if p["guid"] == META["guid"])
    plugin.update(META)
    plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
    plugin["versions"].insert(0, {
        "version": version,
        "changelog": changelog,
        "targetAbi": TARGET_ABI,
        "sourceUrl": source_url,
        "checksum": checksum,
        "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    })
    MANIFEST.write_text(json.dumps(repo, indent=2) + "\n")
    print(f"manifest.json: {version} -> {source_url} (md5 {checksum})")


if __name__ == "__main__":
    main()
