#!/usr/bin/env python3
"""Prototype: narrate one Jellyfin/Seerr item as an mp3 in a mood that fits its genres.

Sources (pick one):
  --jellyfin URL --jellyfin-key KEY [--item-id ID]   (random movie if no id)
  --seerr URL --seerr-key KEY --tmdb-id ID
  --sample                                            (built-in example, no server)

Voice engines (--engine; default auto):
  auto        try each engine in NARRATE_ENGINES order (default below), falling through
              when one is out of quota / has no key / errors. edge is the keyless last resort.
  gemini      GEMINI_API_KEY. Plain-English acting direction ("spooky whisper").
  elevenlabs  ELEVENLABS_API_KEY. eleven_v3 understands [whispers]/[excited] style tags.
  typecast    TYPECAST_API_KEY. ssfm-v31 emotion presets (whisper, happy, toneup...).
  openai      OPENAI_API_KEY. gpt-4o-mini-tts takes plain-English acting instructions.
  edge        free, no key (Microsoft Edge online voices). Mood = voice + rate + pitch.

Keys are read from the environment or from a .env file in this folder or its parent.
"""
import argparse
import asyncio
import base64
import os
import re
import subprocess
import sys
from pathlib import Path

import requests

# ---------------------------------------------------------------- moods
# Order matters: first genre match wins.
MOODS = {
    "scary": {
        "genres": {"horror", "thriller", "mystery"},
        "edge": ("en-US-ChristopherNeural", "-15%", "-8Hz"),
        "openai": ("onyx", "Speak slowly in a low, hushed, ominous voice, like telling a ghost story "
                           "by a campfire. Leave tense pauses before key phrases."),
        "eleven_tag": "[whispers]",
        "gemini": ("Charon", "Read this like a ghost story told by a campfire: slow, low, hushed and ominous, with tense pauses."),
        "typecast": ("tc_6af54d6a6b24a08feffb40b4", "whisper", 1.3),
    },
    "action": {
        "genres": {"action", "adventure", "war", "western", "science fiction", "sci-fi"},
        "edge": ("en-US-GuyNeural", "+8%", "-2Hz"),
        "openai": ("ash", "Deliver like an epic movie-trailer narrator: deep, intense, punchy, "
                          "building energy toward the end."),
        "eleven_tag": "[dramatic]",
        "gemini": ("Fenrir", "Read this like an epic movie-trailer narrator: deep, intense and punchy, building energy to the end."),
        "typecast": ("tc_6a867e6bd49b8f6a07db59da", "toneup", 1.3),
    },
    "happy": {
        "genres": {"comedy", "family", "animation", "music", "musical"},
        "edge": ("en-US-JennyNeural", "+6%", "+6Hz"),
        "openai": ("coral", "Bright, playful and warm, smiling while you speak, light comic timing."),
        "eleven_tag": "[cheerful]",
        "gemini": ("Puck", "Read this brightly and playfully, smiling as you speak, with light comic timing."),
        "typecast": ("tc_647861f227e0958adca41762", "happy", 1.2),
    },
    "romantic": {
        "genres": {"romance"},
        "edge": ("en-US-AriaNeural", "-6%", "+0Hz"),
        "openai": ("shimmer", "Soft, tender and intimate, unhurried, a little wistful."),
        "eleven_tag": "[softly]",
        "gemini": ("Aoede", "Read this softly and tenderly, unhurried and a little wistful."),
        "typecast": ("tc_68f04250d96385a3aa5e8865", "tonedown", 1.0),
    },
    "dramatic": {
        "genres": {"drama", "crime", "history", "documentary"},
        "edge": ("en-US-AndrewNeural", "-5%", "-3Hz"),
        "openai": ("sage", "Serious, measured and grounded, like a prestige drama trailer."),
        "eleven_tag": "[serious]",
        "gemini": ("Orus", "Read this like a prestige drama trailer: serious, measured and grounded."),
        "typecast": ("tc_6af54d6a6b24a08feffb40b4", "tonedown", 1.1),
    },
}
DEFAULT_MOOD = "dramatic"


def pick_mood(genres):
    g = {x.lower() for x in genres}
    for name, m in MOODS.items():
        if g & m["genres"]:
            return name
    return DEFAULT_MOOD


# ---------------------------------------------------------------- sources
def from_jellyfin(url, key, item_id=None):
    h = {"Authorization": f'MediaBrowser Token="{key}"'}
    fields = "Overview,Genres,Taglines,ProductionYear,People,CommunityRating,CriticRating,OfficialRating"
    if item_id:
        r = requests.get(f"{url}/Items", headers=h, params={"Ids": item_id, "Fields": fields}, timeout=15)
    else:
        r = requests.get(f"{url}/Items", headers=h, timeout=15, params={
            "IncludeItemTypes": "Movie,Series", "Recursive": "true", "SortBy": "Random",
            "Limit": 1, "Fields": fields, "HasOverview": "true"})
    r.raise_for_status()
    items = r.json()["Items"]
    if not items:
        sys.exit("No item found")
    it = items[0]
    people = it.get("People", [])
    is_series = it.get("Type") == "Series"
    return {"id": it["Id"], "title": it["Name"], "year": it.get("ProductionYear"), "series": is_series,
            "tagline": (it.get("Taglines") or [None])[0], "overview": it.get("Overview", ""),
            "genres": it.get("Genres", []), "community": it.get("CommunityRating"),
            "critic": it.get("CriticRating"), "official": it.get("OfficialRating"),
            "directors": [p["Name"] for p in people if p.get("Type") == ("Creator" if is_series else "Director")],
            "cast": [p["Name"] for p in people if p.get("Type") == "Actor"]}


def from_seerr(url, key, tmdb_id):
    r = requests.get(f"{url}/api/v1/movie/{tmdb_id}", headers={"X-Api-Key": key}, timeout=15)
    r.raise_for_status()
    m = r.json()
    return {"id": f"tmdb-{tmdb_id}", "title": m["title"], "year": (m.get("releaseDate") or "")[:4],
            "tagline": m.get("tagline"), "overview": m.get("overview", ""),
            "genres": [g["name"] for g in m.get("genres", [])], "community": m.get("voteAverage"),
            "directors": [c["name"] for c in m.get("credits", {}).get("crew", []) if c.get("job") == "Director"],
            "cast": [c["name"] for c in m.get("credits", {}).get("cast", [])]}


SAMPLE = {
    "id": "sample-alien", "title": "Alien", "year": 1979,
    "tagline": "In space, no one can hear you scream.",
    "overview": "During its return to the earth, commercial spaceship Nostromo intercepts a distress "
                "signal from a distant planet. When a three-member team of the crew discovers a chamber "
                "containing thousands of eggs on the planet, a creature inside one of the eggs attacks an "
                "explorer. The entire crew is unaware of the impending nightmare set to descend upon them "
                "when the alien parasite planted inside its unfortunate host is birthed.",
    "genres": ["Horror", "Science Fiction"], "community": 8.2, "critic": 93, "official": "R",
    "directors": ["Ridley Scott"], "cast": ["Sigourney Weaver", "Tom Skerritt", "Veronica Cartwright"],
}


def _join(xs):
    return xs[0] if len(xs) == 1 else ", ".join(xs[:-1]) + " and " + xs[-1]


def _spell_rating(r):
    spell = lambda x: " ".join(x) if x.isalpha() and 1 < len(x) <= 4 else x
    if len(r) > 3 and r[2] == "-" and r[:2].upper() not in ("PG", "TV", "NC"):
        r = r[3:]  # country prefix: "CA-14A" -> "14A"
    return " ".join(spell(p) for p in r.split("-"))


def build_script(item, cast_count=3):
    """Same format as the plugin's ScriptBuilder.cs."""
    parts = []
    if item.get("tagline"):
        t = item["tagline"].strip()
        parts.append(t if t[-1] in ".!?" else t + ".")
    parts.append(f'{item["title"]}{", " + str(item["year"]) if item.get("year") else ""}.')
    kind = "series" if item.get("series") else "film"
    genres = [g.lower() for g in item.get("genres", [])[:3]]
    intro = f'{"An" if genres and genres[0][0] in "aeiou" else "A"} {_join(genres)} {kind}' if genres else f"A {kind}"
    if item.get("directors"):
        intro += (", created by " if item.get("series") else ", directed by ") + _join(item["directors"][:2])
    if item.get("cast"):
        intro += ", starring " + _join(item["cast"][:cast_count])
    if intro != f"A {kind}":
        parts.append(intro + ".")
    if item.get("overview"):
        parts.append(item["overview"].strip())
    scores = []
    if item.get("community"):
        scores.append(f'audiences give it {item["community"]:.1f}'.rstrip("0").rstrip(".") + " out of 10")
    if item.get("critic"):
        scores.append(f'critics, {item["critic"]:.0f} percent')
    rating = f'Rated {_spell_rating(item["official"])}.' if item.get("official") else ""
    if scores:
        sentence = "; ".join(scores)
        rating = (rating + " " if rating else "") + sentence[0].upper() + sentence[1:] + "."
    if rating:
        parts.append(rating)
    return " ... ".join(parts)


# ---------------------------------------------------------------- engines
class QuotaError(Exception):
    """Engine can't be used right now (no key, out of credits, rate-limited)."""


def need(var):
    v = os.environ.get(var)
    if not v:
        raise QuotaError(f"{var} not set")
    return v


def check(r, name):
    if r.status_code in (401, 402, 403, 429) or (r.status_code == 400 and "quota" in r.text.lower()):
        raise QuotaError(f"{name} HTTP {r.status_code}: {r.text[:200]}")
    r.raise_for_status()


def tts_gemini(text, mood, out, model="gemini-3.8-flash-tts"):
    voice, direction = MOODS[mood]["gemini"]
    r = requests.post(f"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
                      timeout=180, headers={"x-goog-api-key": need("GEMINI_API_KEY")},
                      json={"contents": [{"parts": [{"text": f"{direction}\n\n{text}"}]}],
                            "generationConfig": {"responseModalities": ["AUDIO"], "speechConfig": {
                                "voiceConfig": {"prebuiltVoiceConfig": {"voiceName": voice}}}}})
    check(r, "gemini")
    pcm = base64.b64decode(r.json()["candidates"][0]["content"]["parts"][0]["inlineData"]["data"])
    # Gemini returns raw 24 kHz 16-bit mono PCM
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "s16le", "-ar", "24000", "-ac", "1",
                    "-i", "pipe:0", "-b:a", "128k", str(out)], input=pcm, check=True)


def tts_typecast(text, mood, out):
    voice_id, preset, intensity = MOODS[mood]["typecast"]
    r = requests.post("https://api.typecast.ai/v1/text-to-speech", timeout=180,
                      headers={"X-API-KEY": need("TYPECAST_API_KEY")},
                      json={"voice_id": voice_id, "text": text[:2000], "model": "ssfm-v31", "language": "eng",
                            "prompt": {"emotion_type": "preset", "emotion_preset": preset,
                                       "emotion_intensity": intensity},
                            "output": {"audio_format": "mp3", "target_lufs": -16}})
    check(r, "typecast")
    out.write_bytes(r.content)

async def tts_edge(text, mood, out):
    import edge_tts
    voice, rate, pitch = MOODS[mood]["edge"]
    await edge_tts.Communicate(text, voice, rate=rate, pitch=pitch).save(str(out))


def tts_openai(text, mood, out):
    voice, instructions = MOODS[mood]["openai"]
    r = requests.post("https://api.openai.com/v1/audio/speech", timeout=120,
                      headers={"Authorization": f"Bearer {need('OPENAI_API_KEY')}"},
                      json={"model": "gpt-4o-mini-tts", "voice": voice, "input": text,
                            "instructions": instructions, "response_format": "mp3"})
    check(r, "openai")
    out.write_bytes(r.content)


def tts_elevenlabs(text, mood, out, voice_id="JBFqnCBsd6RMkjVDRZzb"):
    tagged = f'{MOODS[mood]["eleven_tag"]} {text}'
    r = requests.post(f"https://api.elevenlabs.io/v1/text-to-speech/{voice_id}", timeout=120,
                      headers={"xi-api-key": need("ELEVENLABS_API_KEY")},
                      json={"text": tagged, "model_id": "eleven_v3"})
    check(r, "elevenlabs")
    out.write_bytes(r.content)


ENGINES = {
    "gemini": tts_gemini,
    "elevenlabs": tts_elevenlabs,
    "typecast": tts_typecast,
    "openai": tts_openai,
    "edge": lambda text, mood, out: asyncio.run(tts_edge(text, mood, out)),
}
DEFAULT_ORDER = "gemini,elevenlabs,typecast,edge"


def synthesize(engine, text, mood, out_base):
    """Returns (engine_used, path). engine='auto' walks NARRATE_ENGINES until one works."""
    order = (os.environ.get("NARRATE_ENGINES", DEFAULT_ORDER) if engine == "auto" else engine).split(",")
    for name in (n.strip() for n in order):
        out = out_base.with_name(f"{out_base.name}.{name}.{mood}.mp3")
        try:
            ENGINES[name](text, mood, out)
            return name, out
        except QuotaError as e:
            print(f"  skip {name}: {e}")
        except Exception as e:  # network/API error: fall through in auto, fail otherwise
            if engine != "auto":
                raise
            print(f"  skip {name}: {type(e).__name__}: {e}")
    sys.exit("No engine succeeded")


def duration(path):
    r = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0",
                        str(path)], capture_output=True, text=True, check=True)
    return float(r.stdout.strip())


def mix_with_theme(voice, theme, out, lead_in=3.0, tail=5.0, music_level=0.8, duck_ratio=12):
    """Theme plays alone for lead_in s, ducks under the voice (sidechain), swells back, fades out.
    The theme loops if it is shorter than the narration."""
    total = lead_in + duration(voice) + tail
    ms = int(lead_in * 1000)
    graph = (
        f"[0:a]aformat=sample_rates=44100:channel_layouts=stereo,adelay={ms}|{ms},apad,asplit=2[v][sc];"
        f"[1:a]aformat=sample_rates=44100:channel_layouts=stereo,volume={music_level}[m];"
        f"[m][sc]sidechaincompress=threshold=0.02:ratio={duck_ratio}:attack=30:release=900[duck];"
        f"[duck][v]amix=inputs=2:duration=first:normalize=0,atrim=0:{total:.2f},"
        f"afade=t=in:d=1.5,afade=t=out:st={total - 3.5:.2f}:d=3.5,loudnorm=I=-16:TP=-1.5[out]"
    )
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-i", str(voice), "-stream_loop", "-1",
                    "-i", str(theme), "-filter_complex", graph, "-map", "[out]", "-t", f"{total:.2f}",
                    "-ar", "44100", "-b:a", "192k", str(out)], check=True)


def load_dotenv():
    here = Path(__file__).resolve().parent
    for f in (here / ".env", here.parent / ".env"):
        if f.exists():
            for line in f.read_text().splitlines():
                k, sep, v = line.strip().partition("=")
                if sep and not k.startswith("#"):
                    os.environ.setdefault(k.strip(), v.strip().strip('"').strip("'"))


# ---------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--jellyfin"); ap.add_argument("--jellyfin-key"); ap.add_argument("--item-id")
    ap.add_argument("--seerr"); ap.add_argument("--seerr-key"); ap.add_argument("--tmdb-id")
    ap.add_argument("--sample", action="store_true")
    ap.add_argument("--engine", choices=["auto", *ENGINES], default="auto")
    ap.add_argument("--mood", choices=list(MOODS), help="override genre-based mood")
    ap.add_argument("--out", default="out")
    ap.add_argument("--theme", help="theme song to mix under the narration (looped/ducked)")
    ap.add_argument("--voice-file", help="skip TTS and mix this existing narration mp3")
    a = ap.parse_args()
    load_dotenv()

    if a.jellyfin:
        item = from_jellyfin(a.jellyfin.rstrip("/"), a.jellyfin_key, a.item_id)
    elif a.seerr:
        item = from_seerr(a.seerr.rstrip("/"), a.seerr_key, a.tmdb_id)
    else:
        item = SAMPLE

    mood = a.mood or pick_mood(item["genres"])
    text = build_script(item)
    out_dir = Path(a.out); out_dir.mkdir(parents=True, exist_ok=True)
    slug = re.sub(r"[^a-z0-9]+", "-", item["title"].lower()).strip("-")
    print(f"{item['title']} | genres={item['genres']} -> mood={mood} engine={a.engine}")
    print(f"script: {text}\n")
    if a.voice_file:
        out = Path(a.voice_file)
    else:
        used, out = synthesize(a.engine, text, mood, out_dir / f"{slug}.{item['id']}")
        print(f"wrote {out} (engine={used})")
    if a.theme:
        mixed = out.with_name(out.stem + ".mixed.mp3")
        mix_with_theme(out, a.theme, mixed)
        print(f"wrote {mixed} (mixed with {a.theme})")


if __name__ == "__main__":
    main()
