# NDLOCR-Lite v2 Vertical Japanese OCR Assets

This directory holds optional pinned NDLOCR-Lite v2 assets used when vertical Japanese OCR mode is selected. Binary `.onnx` weights and `NDLmoji.yaml` are ignored by Git and can be installed as the optional `ocr-vertical-ndlocr` asset package from **Settings -> Models & Resources** (or **Settings -> OCR** / the vertical recommendation banner) into `%LocalAppData%\KotobaSenpai\Packages\ocr-vertical-ndlocr\<version>\`, or staged locally via `scripts/Prepare-NdlocrLite.ps1` (see `docs/asset-packages.md`).

Required files (upstream commit `339d8e458774f8f63b833135df16ccae500eb04a`):
- `deim-s-1024x1024-261124.onnx` (DEIMv2 layout detector)
  - SHA-256: `F9A41C8453DD687F370BEE199FD6D47ECF583CC14F1D839A0B416DB39B356E8C`
- `parseq-ndl-24x768-100-tiny-153epoch-261124.onnx` (PARSeq 100-char line recognizer)
  - SHA-256: `06462B0DBD5B0B8508545C8C3D485CF20DBF4FFA652FE145E69C9E7457080602`
- `NDLmoji.yaml` (character table; decoded as Unicode scalar values)
  - SHA-256: `F6AD5A2DE444B495155866AF811CF1A98309DCAE3225DB802767EA531A2DC529`

Optional cascade acceleration files (used automatically when present):
- `parseq-ndl-24x256-30-tiny-499epoch-261124.onnx`
  - SHA-256: `063EC5B3201BCE79D56C3AD73B5726CF76EC6A82F42E11A89466AE683755296C`
- `parseq-ndl-24x384-50-tiny-278epoch-261124.onnx`
  - SHA-256: `D3DD9E7733AEFF5C9F50687C7DA6E8D01915A0BF07CFBFEFE1D9AC58241C61471`

Licensing notices:
- NDLOCR-Lite is distributed by the National Diet Library (NDL Lab) under **CC BY 4.0**.
- The layout model (`deim-s-1024x1024-261124.onnx`) is distilled from **Meta DINOv3**; preserve upstream attribution and downstream license terms when redistributing.

For development/testing with assets stored elsewhere, set `KOTOBA_NDLOCR_MODEL_DIR`.
See `THIRD-PARTY-NOTICES` for full attribution details.
