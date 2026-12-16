# Native skeletal model test assets

These files provide the custom Wind-Up Leviathan leash test model used by Grabby & Slappy
0.1.375. FPSBooster uses them only as a local proof-of-concept fixture for native character
model rendering and 16-bone deformation.

The runtime copies the embedded files into the plugin config directory under
`NativeSkeletalModel/` and maps them to the original FFXIV asset paths using a Penumbra
temporary mod and a per-object temporary collection.

At runtime, FPSBooster verifies each embedded file by expected length and SHA-256 before mapping it.
See `DLL_REFERENCE_NOTES.md` at the project root for the recovered method flow, exact asset hashes,
and game-path map. See `NOTICE.txt` for the redistribution caveat.
