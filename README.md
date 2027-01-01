# Jellyfin Voice Narrator

A Jellyfin plugin that gives each movie and series a short, trailer-style spoken intro. The voice matches the title's mood and plays over its theme song when you open the details page.

> In space, no one can hear you scream. ... Alien, 1979. ... A horror and science fiction film, directed by Ridley Scott, starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright. ... *(plot)* ... Rated R. Audiences give it 8.2 out of 10; critics, 93 percent.

The narration is saved as the item's theme music, so it plays in [Moonfin](https://github.com/Moonfin-Client) and any other client that supports *Play theme music*.

<img src="docs/images/settings-voices.png" alt="Voice Narrator settings in Jellyfin: engine order, narrator choice and Gemini key" width="640">

## Features

- **Mood-matched delivery.** A horror film gets a hushed ghost-story voice; a comedy gets a bright, playful one.
- **Four voice services with fallback.** Gemini, ElevenLabs, Typecast, and OpenAI or any OpenAI-compatible server. When one runs out of quota, the next takes over.
- **Free, unlimited option.** Point it at a self-hosted server such as [Kokoro-FastAPI](https://github.com/remsky/Kokoro-FastAPI).
- **Your script.** Choose which parts are read and in what order.
- **Music under the voice.** Uses the title's own theme song, or finds or generates music when it has none.
- **Seerr support.** Voices requested titles before they arrive.
- **Reversible.** One task removes every narration and restores the original theme songs.

## Requirements

- Jellyfin **12.4**. For 10.11, [build it yourself](#build-from-source).
- **Write access to the media folders** for Jellyfin. Docker setups often mount media read-only (`:ro`).
- Each movie in **its own folder**. Movies sitting loose in a shared folder are skipped.
- An API key for at least one voice service, or a self-hosted OpenAI-compatible server.
- A client with *Play theme music* turned on.

## Install

1. In Jellyfin, open **Dashboard → Plugins**, go to the repository settings, and add:

   ```
   https://raw.githubusercontent.com/am2222/jellyfin-voice-narrator/main/manifest.json
   ```

2. Install **Voice Narrator** from the catalog and restart Jellyfin.

To install by hand, download the zip from [Releases](https://github.com/am2222/jellyfin-voice-narrator/releases), unzip it into `<jellyfin config>/plugins/VoiceNarrator_<version>/`, and restart Jellyfin.

## Get started

1. Open **Dashboard → Plugins → Voice Narrator** and enter a key for at least one voice service. Gemini keys are available at [aistudio.google.com/apikey](https://aistudio.google.com/apikey).
2. Run **Generate voice narrations** from **Dashboard → Scheduled Tasks**. After that it runs daily at 3 AM.
3. Open a narrated title in your client.

Each run makes at most 10 new narrations by default, to protect free quotas. Raise *Max new narrations per run* to get through a large library faster, or set it to `0` for no limit.

## Configuration

### Voice services

Services are tried in *Engine order*. One that has no key or is out of quota is skipped for the rest of the run.

| Engine | Default model | How the mood is set |
| --- | --- | --- |
| `gemini` | `gemini-3.8-flash-tts` | Acting direction in plain English |
| `elevenlabs` | `eleven_v3` | Audio tags such as `[whispers]` |
| `typecast` | `ssfm-v31` (fixed) | Emotion presets |
| `openai` | `gpt-4o-mini-tts` | Acting direction in plain English |

For a self-hosted server, set the *OpenAI-compatible base URL* (for example `http://host:8880/v1`) and the model name it expects. The API key can stay empty.

### Moods

The title's first genre that appears below decides the mood. Titles with no match, including plain "Drama", are read as dramatic.

| Mood | Genres | Default narrator |
| --- | --- | --- |
| Scary | Horror, Thriller, Mystery | Man |
| Action | Action, Adventure, War, Western, Science Fiction | Man |
| Happy | Comedy, Family, Animation, Music, Musical, Kids | Woman |
| Romantic | Romance | Woman |
| Dramatic | Crime, History, Documentary, everything else | Man |

Set *Narrator* to always use a man or a woman instead, and pick specific voices for each service under *Voices*.

### Narration order

List the parts to read, separated by commas or arrows. Parts you leave out aren't read.

```
tagline, title, year, genres, director, cast, runtime, overview, rating, scores
```

That is the default. A shorter version could be `title -> year -> overview -> cast`. Runtime is read for movies only, and needs *Mention runtime*, which is off by default.

<img src="docs/images/settings-narration.png" alt="Narration settings: order of the parts, what to mention, and the limit per run" width="640">

### Music

The first of these that is available plays under the voice:

1. The title's own theme song.
2. Its theme song from [ThemerrDB](https://github.com/LizardByte/ThemerrDB), downloaded with yt-dlp.
3. Music from the movie's end credits.
4. A file from your own background music folder, named after the mood (`scary.mp3`, `action.mp3`, `happy.mp3`, `romantic.mp3`, `dramatic.mp3`) or `default.mp3`.
5. Music generated to match the mood.

### Seerr

Enter your Seerr URL and API key to voice pending and downloading requests ahead of time, up to 5 per run by default. When the title arrives, the next run uses the voice it already made.

## What it changes on disk

In each movie or series folder:

| Path | Contents |
| --- | --- |
| `theme-music/narration.mp3` | The finished narration |
| `.voice-narrator/originals/` | Your original theme songs |
| `.voice-narrator/music/` | Downloaded and end-credits music |
| `.voice-narrator/speech.*` | The voice without music, so music changes don't use quota |
| `.voice-narrator/state.json` | What was generated, so unchanged titles are skipped |

## Uninstall

Run **Remove voice narrations** from **Dashboard → Scheduled Tasks** *before* uninstalling the plugin. It deletes the narrations and puts your original theme songs back.

## Troubleshooting

| Problem | Check |
| --- | --- |
| Nothing plays | *Play theme music* is on in the client, and `theme-music/narration.mp3` exists in the title's folder. |
| A title is skipped | It has an overview, and a movie is in its own folder. If you turned off mixing with theme songs, titles that have one are skipped. |
| Narrations fail | Jellyfin can write to the media folder. |
| The run stops early | It reached *Max new narrations per run*, or every voice service is out of quota or has no key. The Jellyfin log says which. |

## Build from source

Needs the .NET 10 SDK.

```bash
cd plugin
./package.sh        # creates dist/VoiceNarrator.zip
dotnet test Jellyfin.Plugin.VoiceNarrator.Tests
```

For Jellyfin 10.11:

```bash
./package.sh -p:JellyfinVersion=10.11.5 -p:TargetFramework=net9.0
```

### Repository layout

- `plugin/`: the plugin and its tests. [plugin/README.md](plugin/README.md) explains how it works in more depth.
- `prototype/`: a standalone Python script for trying voices on one title. It needs ffmpeg. After `pip install -r requirements.txt`, run `python narrate.py --sample`.
- `manifest.json`: the plugin catalog that Jellyfin reads.

### Releasing

Push a tag such as `v0.6.0.0`. GitHub Actions runs the tests, publishes the release, and updates `manifest.json` on `main`.

## License

[GPL-3.0](LICENSE), the same license as the Jellyfin packages the plugin is built on.
