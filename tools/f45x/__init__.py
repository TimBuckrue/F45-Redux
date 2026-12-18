"""F45-Redux extractor library (runs on RETUBED's bundled Python 3.12: UnityPy, Pillow, texture2ddecoder,
etcpak; no numpy). Reads the player's own H3VR install, writes a local cache; it never writes into the install."""
FORMAT_VERSION = 8
# 2.10 (plugin 4.0): run by the plugin; same cache format and content as 2.9
# 2.11 (plugin 4.3, cache format 8): H3VR's six flashlight attachments under lights/ for the Vendo
# 2.11.1 (plugin 4.3): the trees' vertex colors stored at their real 8-bit values (2.11.0 clamped them to 0 or 255)
# 2.11.2 (plugin 4.3.1): with --progress, "@@F45 step" and "@@F45 count" lines for the Hub's tile; the cache is as 2.11.1's
EXTRACTOR_VERSION = "2.11.2"
