# VOICEVOX Nemo Offline TTS Assets

This directory holds the pinned offline TTS assets bundled with KotobaSenpai installers. The binary assets are ignored by Git and staged locally via `scripts/Prepare-VoicevoxNemo.ps1`.

Required files:
- `voicevox_core.dll` (`VOICEVOX/voicevox_core` `0.17.2`, MIT License)
- `voicevox_onnxruntime.dll` (`VOICEVOX/onnxruntime-builder` `voicevox_onnxruntime-1.23.2`, VOICEVOX ONNX Runtime Terms)
- `VOICEVOX-ONNXRUNTIME-TERMS.txt`
- `open_jtalk_dic_utf_8-1.11/` (`r9y9/open_jtalk` `v1.11.1`, Modified BSD License)
- `n0.vvm` (`VOICEVOX/voicevox_vvm` `0.18.0`, all 9 VOICEVOX Nemo neutral voices)

For development/testing with assets stored elsewhere, set `KOTOBA_TTS_MODEL_DIR`.
See `THIRD-PARTY-NOTICES` for attribution and licensing details.
