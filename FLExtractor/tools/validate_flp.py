"""Independent check of a generated .flp using PyFLP (pip install pyflp).

Usage: python tools/validate_flp.py <project.flp>
"""
import sys

import pyflp
from pyflp import _events
from pyflp.arrangement import ArrangementID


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


def main(path: str) -> int:
    project = pyflp.parse(path)
    print(f"Version : {project.version}")
    print(f"Tempo   : {project.tempo}")
    print(f"PPQ     : {project.ppq}")
    print(f"Title   : {project.title!r}  Artists: {project.artists!r}")
    for ch in project.channels:
        print(f"Channel {ch.iid}: {type(ch).__name__:<10} name={ch.display_name!r} "
              f"sample={getattr(ch, 'sample_path', None)} insert={ch.insert}")
    channels = {ch.iid: ch for ch in project.channels}
    for arr in project.arrangements:
        print(f"Arrangement {arr.iid}: {arr.name!r}")
        # Read raw playlist entries: PyFLP's arr.tracks only lists tracks that have
        # track-settings events, which FLExtractor deliberately does not write.
        if ArrangementID.Playlist not in arr.events.ids:
            continue
        for item in arr.events.first(ArrangementID.Playlist):
            track = 499 - item["track_rvidx"] + 1
            if item["item_index"] <= item["pattern_base"]:
                what = f"clip '{channels[item['item_index']].display_name}'"
            else:
                what = f"pattern {item['item_index'] - item['pattern_base']}"
            print(f"  track {track}: {what} pos={item['position']} len={item['length']} "
                  f"offsets=({item['start_offset']}, {item['end_offset']})")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
