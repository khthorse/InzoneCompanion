# Roadmap

## Phase 1 — Application foundation
- [x] Create WPF application scaffold
- [x] Add dark dashboard layout
- [x] Add COM-port enumeration placeholder
- [x] Add Windows CI build workflow
- [ ] Build and test on Windows

## Phase 2 — Safe device discovery
- [ ] Identify the INZONE H9 USB dongle by VID/PID
- [ ] Open and close the serial port reliably
- [ ] Implement protocol framing and checksum validation
- [ ] Add read-only device identification and battery parsing
- [ ] Log raw responses for debugging without sending unknown commands

## Phase 3 — Headset controls
- [ ] Noise-cancelling / ambient / off modes
- [ ] Ambient level and voice focus
- [ ] Headphone volume and game/chat balance
- [ ] Microphone mute state and sidetone
- [ ] Low-battery notifications

## Phase 4 — Windows integration
- [ ] System tray icon and popup
- [ ] Settings persistence
- [ ] Start with Windows option
- [ ] Installer and GitHub releases

Features should only be marked complete after they have been tested against the actual H9 hardware.
