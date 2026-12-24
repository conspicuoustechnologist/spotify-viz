# Spotify Viz

A Winamp-style spectrum analyzer for Windows. It listens only to Spotify, or plays your own music files.

![Neon theme in full screen with the CRT, synthwave grid and code rain effects](docs/neon-crt-fullscreen.png)

![Small window in CRT mode with its monitor bezel](docs/crt-window.png)

## What it does

- Classic Winamp bars or stacked LEDs, with more bars as the window grows
- Themes: Winamp classic, Neon, Conspicuous Technologist, and colors taken from the album art
- CRT mode, a synthwave grid, code rain, and an adjustable see-through mode
- Shows the artist, title and album, with the album cover and an LED timer. Hover over the cover to see it bigger. Click the timer to switch between time played and time left.
- Plays MP3, WMA, M4A, AAC, FLAC, WAV and OGG files from a simple playlist
- Ignores every other app, so notifications and browser tabs don't move the bars
- Remembers your settings and your playlist

It needs no Spotify login or API key. It reads the audio Windows is already playing, and nothing is recorded or sent anywhere.

## What you need

- 64-bit Windows 10 version 2004 or newer, or Windows 11
- The Spotify desktop app (the web player won't work), unless you only want to play your own files
- A graphics driver with OpenGL 3.3 or newer

## Running it

Run `SpotifyViz.exe` and play something. There is nothing to install. The app isn't signed, so Windows may show a warning the first time. Click "More info", then "Run anyway".

## Playing your own music

Drop files or a folder on the window, or right-click and pick "Open files" or "Open folder". That starts a new list. Drop onto the playlist window to add to the list instead. Double-click a song to play it, and press `Delete` to take songs off the list (the files stay where they are). Use `Ctrl` or `Shift` to select several, and drag them to change the order. "Back to Spotify" in the right-click menu switches back.

The playlist sticks to the visualizer and uses the same theme and see-through setting. It has its own size, so drag its edges to resize it. Drag it away by the empty space at the top to make it float, and drag it back to the top or bottom edge to attach it again. Drag the slider to move around in the song.

## Controls

- Drag the middle to move it. Drag an edge or use the mouse wheel to resize it.
- Right-click for the full menu, including the theme picker and the see-through slider.
- `O` open files
- `P` show or hide the playlist
- `Space` play or pause your own music, `Left` and `Right` for previous and next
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
- `Player.cs` plays music files
- `Playlist.cs` is the playlist window

Not affiliated with Spotify or Winamp.
