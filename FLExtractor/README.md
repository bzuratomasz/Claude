# FLExtractor

Turns a song into a ready-to-remix **FL Studio project**, rebuilt from samples cut out of the song:

1. finds the song in your local music library by name (ID3 tags or file name), or takes a file path,
2. converts it to 44.1 kHz WAV,
3. detects **tempo (BPM)** and **musical key** (with Camelot code),
4. splits it into **stems** with [Demucs](https://github.com/facebookresearch/demucs):
   vocals, drums, bass, other (+ guitar, piano with `htdemucs_6s`),
5. **drums**: finds kick, snare and hi-hat hits, cuts one **one-shot** of each onto a Sampler
   channel and writes one-bar **drum patterns** that replay the beat (identical bars share a pattern),
6. **vocals, bass, other** (synths, FX): cuts each stem into N-bar **samples** on the bar grid;
   parts that repeat share one sample,
7. writes a `.flp` with tempo set, drum patterns on track 1, each stem's samples as audio clips on
   its own track and mixer insert, and the original drum stem and full mix in the Channel Rack as
   references.

Use `--no-rebuild` for the old layout: each whole stem as one audio clip on its own track.

```
Documents\FLExtractor\Daft Punk - One More Time\
  Daft Punk - One More Time.flp
  Samples\Drums\Kick.wav  Snare.wav  HiHat.wav
  Samples\Vocals\Vocals 01.wav  Vocals 02.wav ...
  Samples\Bass\Bass 01.wav ...      Samples\Other\Other 01.wav ...
  Stems\drums.wav  bass.wav  other.wav  vocals.wav
  Original\Daft Punk - One More Time.wav
  README-REMIX.txt          (BPM, key, track/mixer layout, how to edit)
```

## Limits — read this first

A finished song is a mixed-down audio file. The producer's **VST plugins, presets, MIDI, and raw
samples are not inside it** and can't be recovered from it. FLExtractor gives you the closest
practical thing: samples and patterns cut from AI-separated stems, at the right tempo, laid out for
remixing. Expect:

- bleed and artifacts in the AI-separated stems (and so in the samples), especially on dense mixes,
- approximate detection: tempo, downbeat, drum hits and "same part" matching are automatic and can be
  off; patterns assume 4/4 on a 16th grid; check against the metronome and the reference channels,
- only kick, snare and hi-hat as one-shots: cymbals, toms and percussion are not rebuilt.

Use audio you own or have the rights to remix.

## Setup

- Windows 10/11, .NET 9 SDK
- Python 3.10+ with Demucs, for stem separation (optional; without it the full mix is chopped and no drum patterns are placed):

```powershell
.\install-deps.ps1
```

An NVIDIA GPU makes separation much faster (a few seconds per song instead of minutes on CPU).

## Usage

```powershell
dotnet run --project src\FLExtractor -- "one more time daft punk"
dotnet run --project src\FLExtractor -- "D:\Music\track.mp3" --model htdemucs_6s
dotnet run --project src\FLExtractor -- "song name" --library D:\Music --out D:\Remixes --bpm 124
```

| Option | Meaning |
|---|---|
| `--library <dir>` | Folder to search (repeatable). Default: `Music` and `Downloads` in your profile |
| `--out <dir>` | Output folder (default `Documents\FLExtractor`) |
| `--model <name>` | `htdemucs` (4 stems, default), `htdemucs_ft` (better, slower), `htdemucs_6s` (+ guitar, piano) |
| `--python <exe>` | Python that has Demucs installed |
| `--bpm <value>` | Override detected tempo |
| `--stems <dir>` | Use stems you already have (e.g. from another separator) instead of Demucs |
| `--no-separate` | Skip separation |
| `--chop-bars <n>` | Length of the samples cut from vocals/bass/other, in bars: 1, 2, 4 or 8 (default 2) |
| `--similarity <x>` | How alike two chunks must be to share one sample, 0.5-1 (default 0.92; 1 = never share) |
| `--no-rebuild` | Whole stems on the playlist instead of rebuilding the song from samples |
| `--yes` | Take the best match without asking |

## How the rebuild works / editing in FL

- **Grid**: bar 1 starts at the first downbeat found in the drums. Audio before it (a pickup)
  goes into bar 1 and the song's first downbeat lands on bar 2.
- **Drums**: Kick / Snare / HiHat are Sampler channels playing `Drums 1..n` patterns, one per bar
  on track 1. Load your own sample into the **Kick** channel and the whole song uses it; open a
  pattern in the **piano roll** to change the beat (every bar using that pattern changes).
- **Stems**: each sample is its own channel, all routed to the stem's mixer insert. Editing a
  sample changes every place it plays; right-click a clip > **Make unique** to change one
  occurrence only. Put **effects on the stem's insert** to process the whole part.
- **References**: "Drums (original stem)" and "Full Mix (reference)" sit in the Channel Rack, not on
  the playlist; drag them in for A/B or to bring back cymbals and toms.
- Without Demucs stems the full mix is chopped instead, and drum patterns are created but not
  placed (they would double the drums).

## Project layout

```
src/FLExtractor/
  Program.cs, ExtractorOptions.cs   CLI
  ProjectExporter.cs                pipeline
  ProjectExporter.Rebuild.cs        rebuild mode: samples, patterns, README-REMIX notes
  SongLocator.cs                    library search (TagLib#)
  Audio/AudioDecoder.cs             decode/convert (NAudio)
  Analysis/                         FFT, tempo and key detection
  Analysis/DrumTranscriber.cs       kick/snare/hi-hat hits on a 16th grid, first downbeat
  Rebuild/                          SongGrid (bar mapping, pickup), DrumKitBuilder (one-shots,
                                    patterns), StemChopper (bar chunks, shared samples)
  Separation/DemucsSeparator.cs     runs Demucs through Python
  Flp/                              .flp writer (event stream, channels, patterns, playlist)
tests/FLExtractor.Tests/            xunit tests
tools/validate_flp.py               cross-checks a generated .flp with PyFLP
```

The `.flp` writer follows the community-documented format (as used by PyFLP): audio-clip channels
(type 4) and Sampler channels with sample paths and mixer routing, step patterns, and an
arrangement whose playlist holds pattern and audio clips.
