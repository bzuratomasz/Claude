# FLExtractor

Turns a song into a ready-to-remix **FL Studio project**:

1. finds the song in your local music library by name (ID3 tags or file name), or takes a file path,
2. converts it to 44.1 kHz WAV,
3. detects **tempo (BPM)** and **musical key** (with Camelot code),
4. splits it into **stems** with [Demucs](https://github.com/facebookresearch/demucs):
   vocals, drums, bass, other (+ guitar, piano with `htdemucs_6s`),
5. writes a `.flp` with tempo set, each stem as an audio clip on its own playlist track and
   mixer insert, plus the full mix in the Channel Rack for A/B reference.

```
Documents\FLExtractor\Daft Punk - One More Time\
  Daft Punk - One More Time.flp
  Stems\drums.wav  bass.wav  other.wav  vocals.wav
  Original\Daft Punk - One More Time.wav
  README-REMIX.txt          (BPM, key, track layout)
```

## Limits — read this first

A finished song is a mixed-down audio file. The producer's **VST plugins, presets, MIDI, and raw
samples are not inside it** and can't be recovered from it. FLExtractor gives you the closest
practical thing: AI-separated stems at the right tempo, laid out for remixing. Stems will have
some bleed and artifacts, especially on dense mixes.

Use audio you own or have the rights to remix.

## Setup

- Windows 10/11, .NET 9 SDK
- Python 3.10+ with Demucs, for stem separation (optional; without it you get a full-mix project):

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
| `--yes` | Take the best match without asking |

## Project layout

```
src/FLExtractor/
  Program.cs, ExtractorOptions.cs   CLI
  ProjectExporter.cs                pipeline
  SongLocator.cs                    library search (TagLib#)
  Audio/AudioDecoder.cs             decode/convert (NAudio)
  Analysis/                         FFT, tempo and key detection
  Separation/DemucsSeparator.cs     runs Demucs through Python
  Flp/                              .flp writer (event stream, audio clips, playlist)
tests/FLExtractor.Tests/            xunit tests
tools/validate_flp.py               cross-checks a generated .flp with PyFLP
```

The `.flp` writer follows the community-documented format (as used by PyFLP): audio-clip channels
(type 4) with sample paths and mixer routing, and an arrangement whose playlist holds one clip
per track.
