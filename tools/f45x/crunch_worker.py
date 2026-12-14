"""Unpack one crunched texture (stdin -> stdout), in a child process so a native fault cannot take the extractor down.
Unity 5.6 writes the original crunch format: texture2ddecoder.unpack_crunch. (unpack_unity_crunch is for Unity 2017.3+;
fed 5.6 data it corrupted memory and crashed the extractor at random points - found while writing this tool.)"""
import sys

import texture2ddecoder


def main():
    data = sys.stdin.buffer.read()
    out = texture2ddecoder.unpack_crunch(data)   # Unity 5.6 crunch is the original format (UnityPy: unpack_crunch before 2017.3)
    sys.stdout.buffer.write(out)
    sys.stdout.buffer.flush()


if __name__ == "__main__":
    main()
