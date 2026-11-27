"""Independent check of a generated .flp using PyFLP (pip install pyflp).

Usage: python tools/validate_flp.py <project.flp> [max notes shown per pattern, default 12]
"""
import sys

import pyflp
from pyflp import _events
from pyflp.arrangement import ArrangementID
from pyflp.channel import ChannelID


# PyFLP 2.x calls EventEnum(id) on a member-less Enum, which Python 3.12+ refuses.
# Route that call to PyFLP's own lookup (_missing_) instead.
_meta = type(_events.EventEnum)
_original_call = _meta.__call__


def _patched_call(cls, value, *args, **kwargs):
    if cls is _events.EventEnum and not args and not kwargs:
        if isinstance(value, _events.EventEnum):
            return value
        return _events.EventEnum._missing_(int(value))
    return _original_call(cls, value, *args, **kwargs)


_meta.__call__ = _patched_call

MAX_NOTES = 12


def main(path: str) -> int:
    project = pyflp.parse(path)
    print(f"Version : {project.version}")
    print(f"Tempo   : {project.tempo}")
    print(f"PPQ     : {project.ppq}")
    print(f"Title   : {project.title!r}  Artists: {project.artists!r}")
    for ch in project.channels:
        # PyFLP reports an audio clip (raw type 4, sample, empty plugin name) as Sampler too.
        raw_type = ch.events.first(ChannelID.Type).value
        print(f"Channel {ch.iid}: {type(ch).__name__:<10} type={raw_type} name={ch.display_name!r} "
              f"sample={getattr(ch, 'sample_path', None)} insert={ch.insert}")
    channels = {ch.iid: ch for ch in project.channels}
    print_patterns(project, channels)
    pattern_refs = clip_refs = 0
    for arr in project.arrangements:
        print(f"Arrangement {arr.iid}: {arr.name!r}")
        # Read raw playlist entries: PyFLP's arr.tracks only lists tracks that have
        # track-settings events, which FLExtractor deliberately does not write.
        if ArrangementID.Playlist not in arr.events.ids:
            continue
        for item in arr.events.first(ArrangementID.Playlist):
            track = 499 - item["track_rvidx"] + 1
            if item["item_index"] <= item["pattern_base"]:
                clip_refs += 1
                ch = channels.get(item["item_index"])
                what = f"clip '{ch.display_name if ch else '<missing channel %d>' % item['item_index']}'"
            else:
                pattern_refs += 1
                what = f"pattern {item['item_index'] - item['pattern_base']}"
            print(f"  track {track}: {what} pos={item['position']} len={item['length']} "
                  f"offsets=({item['start_offset']}, {item['end_offset']})")
    print(f"Playlist items: {pattern_refs} pattern(s), {clip_refs} audio clip(s)")
    return 0


def print_patterns(project, channels) -> None:
    max_notes = MAX_NOTES
    try:
        patterns = list(project.patterns)
    except Exception as exc:  # report, keep validating the rest
        print(f"Patterns: PyFLP failed: {type(exc).__name__}: {exc}")
        return
    print(f"Patterns: {len(patterns)}")
    for pat in patterns:
        notes = list(pat.notes)
        print(f"Pattern {pat.iid}: name={pat.name!r} notes={len(notes)}")
        for n in notes[:max_notes]:
            ch = channels.get(n.rack_channel)
            ch_name = ch.display_name if ch else "<missing>"
            print(f"    pos={n.position:<5} rack_channel={n.rack_channel} ({ch_name}) "
                  f"key={n['key']} ({n.key}) vel={n.velocity} len={n.length}")
        if len(notes) > max_notes:
            print(f"    ... {len(notes) - max_notes} more")


if __name__ == "__main__":
    if len(sys.argv) > 2:
        MAX_NOTES = int(sys.argv[2])
    sys.exit(main(sys.argv[1]))
