# Protocol implementation

The Sony INZONE H9 USB dongle protocol is undocumented by Sony. Treat all protocol details as unverified until confirmed against real hardware.

Implementation order:
1. Add USB device identification for VID 054C / PID 0E53.
2. Open the selected serial interface with explicit cancellation and disposal.
3. Implement framing and checksum validation based on independently verified captures.
4. Begin with read-only identification and battery queries.
5. Add parsing tests using captured responses.

Do not send unknown commands, guessed packets, or firmware-update operations. Never display fabricated device state.
