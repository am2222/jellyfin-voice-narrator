# Jellyfin Voice Narrator

A Jellyfin 12.4 plugin. On a schedule it writes a short, trailer-style spoken intro for each movie and series and saves it as the item's **theme song**, so Moonfin (and any client with *Play theme music* on) plays it on the details page.

> In space, no one can hear you scream. ... Alien, 1979. ... A horror and science fiction film, directed by Ridley Scott, starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright. ... *(plot)* ... Rated R. Audiences give it 8.2 out of 10; critics, 93 percent.

## How it works

1. **Scheduled task** *Voice Narrator → Generate voice narrations* (daily, 3 AM) walks movies and series. It narrates at most *Max new narrations per run* items each time.
2. **Script.** Built from tagline, title and year, genres, director (or creator), top-billed cast, overview, age rating, and audience and critic scores. Each part can be turned off.
3. **Mood** comes from the genres: scary, action, happy, romantic or dramatic. Each mood maps to a voice and delivery for every engine.
4. **Voice engines** are tried in order. When one is out of quota or has no key, the next is used for the rest of the run:
   - `gemini` — acting direction in plain English.
   - `elevenlabs` — v3 `[whispers]`/`[dramatic]` tags.
   - `typecast` — emotion presets.
   - `openai` — OpenAI, or any OpenAI-compatible server such as a self-hosted Kokoro-FastAPI, for free speech with no limits.
5. **Mixing.** If the item already has a theme song, the narration is mixed over it with ffmpeg: music intro, music ducked under the voice, then swell and fade out. The original moves to the hidden `.voice-narrator/originals/`.
6. **Output.** `<item folder>/theme-music/narration.mp3`, then the item is refreshed so the theme song appears right away. Items are regenerated only when their script or mix settings change. This is tracked in `.voice-narrator/state.json`.

### Seerr requests (pre-generation)

With a Seerr URL and API key set, each run also reads Seerr's pending and downloading requests and voices them ahead of time. It voices up to *Max requested titles to voice per run* each run, using Seerr's metadata (TMDB). The speech is kept unmixed in the plugin's data folder, keyed by TMDB id, because the theme song is only known on arrival. When the title shows up in the library, the next run reuses that voice instead of calling a voice service again, mixes it over the theme song and deletes the cached copy. Entries for requests that never arrive are deleted after 180 days.

*Remove voice narrations* (a manual task) deletes every narration and puts the original theme songs back. Run it before uninstalling.

## Requirements

- Jellyfin **12.4** (net10.0). For 10.11: `./package.sh -p:JellyfinVersion=10.11.5 -p:TargetFramework=net9.0`.
- Jellyfin needs **write access to the media folders**. Docker setups often mount media `:ro`.
- Each movie must be in **its own folder**. Movies sitting loose in a shared folder are skipped.
- Clients need *Play theme music* turned on. In Moonfin it's in the settings, with a volume control.

## Build and install

```bash
./package.sh                      # -> dist/VoiceNarrator.zip
```
Unzip it into `<jellyfin config>/plugins/VoiceNarrator_0.1.0.0/` and restart Jellyfin. Then open Dashboard → Plugins → Voice Narrator, enter your API keys, and run the task from Dashboard → Scheduled Tasks.

## Tests

```bash
dotnet test Jellyfin.Plugin.VoiceNarrator.Tests
```
