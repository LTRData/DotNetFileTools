# DotNetFileTools architecture

Independent file, binary, image and archive tools; not one application or a new general-purpose library.

| Projects | Responsibility |
| --- | --- |
| checksum, hexdump, ExtractExeNetStrings | Hashing, byte display, user-string metadata inspection |
| peinfo | PE/ELF inspection, API-set resolution, archive and image entry inspection; ELFDependencyTree/ELFDynamicSymbols support dependency analysis |
| netcheck, TestAssembly | Reflection-based assembly inspection, with runtime loading constraints |
| picmetadump, PictureOnMap | Metadata extraction, location output and Windows shell integration |
| reged, VhdBlockBackup | Offline hive editing and changed-block differencing backups |
| ZipIO, NetCompress, ReplaceText, splitbystr, txtcnv | Archive, compression, text and stream operations |
| setpkgver | NuGet package version inspection and optional project-file updates |
| TestProject | xUnit tests for peinfo/reged |

Each executable owns its command parsing and presentation. Shared format implementations belong in DiscUtils, Cabinet and Library; use appropriate packages for storage, native I/O, compression, metadata and geodesy rather than creating duplicate implementations. PE/ELF dependency analysis is static, not proof of actual runtime resolution; reflection-based tools have different loading semantics. Preserve versioned symbols and platform-specific loader search behavior.

The write boundary matters: reged edits hives or writable backing images, VhdBlockBackup produces a differencing image against the backup parent (merge is separate), and ZipIO/ReplaceText can mutate files. Preserve read-only WIM access and the distinction between analysis and explicit changes. Review archive extraction path handling, stream ownership and error reporting. PictureOnMap is the Windows Forms exception; retain its separate elevation and shell integration behavior.

Projects depend on shared packages, not an application-to-application framework. Respect the separate Arsenal Image Mounter license and existing asset provenance in README.
