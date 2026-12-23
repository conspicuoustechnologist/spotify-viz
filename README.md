# Spotify Viz

A Winamp-style spectrum analyzer for Windows that only listens to Spotify.

![Neon theme in full screen with the CRT, synthwave grid and code rain effects](docs/neon-crt-fullscreen.png)

![Small window in CRT mode with its monitor bezel](docs/crt-window.png)

## What it does

- Classic Winamp bars or stacked LEDs, with more bars as the window grows
- Themes: Winamp classic, Neon, Conspicuous Technologist, and colors taken from the album art
- CRT mode, a synthwave grid, code rain, and a see-through mode with adjustable bars
- Shows the artist, title and album
- Ignores every other app, so notifications and browser tabs don't move the bars
- Remembers your settings

It needs no Spotify login or API key. It reads the audio Windows is already playing, and nothing is recorded or sent anywhere.

## What you need

- 64-bit Windows 10 version 2004 or newer, or Windows 11
- The Spotify desktop app (the web player won't work)
- A graphics driver with OpenGL 3.3 or newer

## Running it

Run `SpotifyViz.exe` and play something. There is nothing to install. The app isn't signed, so Windows may show a warning the first time. Click "More info", then "Run anyway".

## Controls

- Drag the middle to move it. Drag an edge or use the mouse wheel to resize it.
- Right-click for the full menu, including the theme picker and the see-through slider.
- `T` next theme
- `L` LED style
- `N` song title
- `R` code rain
- `G` synthwave grid (bigger sizes only)
- `C` CRT mode
- `S` see-through
- `+` and `-` bigger and smaller
- `F11` or double-click for full screen, `Esc` to leave it

Settings are saved in `%APPDATA%\SpotifyViz\settings.txt`.

## Building it

Run `build.cmd`. It uses the C# compiler that comes with Windows, so there is nothing to download.

- `SpotifyViz.cs` captures the audio, works out the bars and runs the window
- `Gl.cs` has the OpenGL setup and the shaders
- `Track.cs` gets the song info and album art colors

Not affiliated with Spotify or Winamp.
