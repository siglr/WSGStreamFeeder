# WSG Stream Feeder 1.3.9 - local antivirus and release review

Reviewed 2026-12-05 on Guy-Gaming. Microsoft Defender scans of the final release directory and ZIP completed with exit code 0 and no threats. The release was built from source commit fa07813.

| Evidence | Result |
| --- | --- |
| Engine | Microsoft Defender 1.1.26100.4 |
| Signatures | 1.463.622.0, updated 2026-12-05 08:08 EST |
| Protection | Antivirus and real-time protection enabled |
| Desktop ZIP size | 1,109,456 bytes |
| Desktop ZIP SHA-256 | 53bad87cc708610e0633a2d2b95d941c1b3cf58388a095fde125868793b3c06a |
| Release authenticity | Both original-key RSA signatures, 15 managed file hashes, ZIP contents, size and SHA-256 verified |
| Authenticode | App and updater are NotSigned; release signatures are separate |
| Automated tests | 160 compatibility, 13 window lifecycle, 28 signing and 39 updater checks passed |
| Optional EFB bridge | SHA-256 c1a4fff03ed9703c4b042b3ca63ae049564296931b95972ab1bd2144f28ba4c4; prior Defender scan on HYPNOFONIA found no threats |

Both final scans used MpCmdRun.exe with ScanType 3 and DisableRemediation, without changing real-time protection or exclusions. No sample was submitted to an external scanner. The optional bridge is distributed separately and is not part of the signed desktop update package.

Live MSFS verification covered a World Map departure-only flight. Arrival-only, EFB-only and dual-PC operation were not live-tested. Automated checks cover route priority, clearing, freshness and file output. This review applies to these exact bytes and Defender versions, not every antivirus vendor.

The existing embedded update verification key is unchanged. The release is not an Authenticode-trusted Windows publisher signature.