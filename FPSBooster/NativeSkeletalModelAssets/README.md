# Native skeletal model test assets

Fixture: the custom Wind-Up Leviathan leash model from Grabby & Slappy 0.1.375. FPSBooster embeds it only for local native-character rendering and 16-bone deformation research.

At runtime, the plugin copies the embedded files to its config directory under `NativeSkeletalModel/` and maps them to the original FFXIV resource paths through a Penumbra temporary mod and per-object temporary collection. Each file is checked against its expected length and SHA-256 before mapping.

See the root `DLL_REFERENCE_NOTES.md` for recovered method flow, exact hashes, and game-path mappings; see `NOTICE.txt` for the redistribution caveat.
