# Hexor 1.0.35

## Vendor injection reliability
- Fixed Steam vendor injection missing NativePacks data: the console now stages the injector's `NativePacks` folder next to the copied helper, so runtime pack dependencies are present during injection.
- Improved injector failure diagnostics by surfacing injector stdout/stderr, clarifying exit code `-1`, and treating delayed helper self-exit as success when the target process remains alive.

## Installation
This update installs automatically: at launch and while the console is open. The console restarts itself after the install.
