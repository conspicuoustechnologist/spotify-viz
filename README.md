# Spotify Viz

A Winamp-style spectrum analyzer for Windows. It listens only to Spotify, or plays your own music files.

![MTV mode, with the visualizer inside an old TV set](docs/tv.png)

![Neon theme in full screen with the CRT, synthwave grid and code rain effects](docs/neon-crt-fullscreen.png)

![Small window in CRT mode with its monitor bezel](docs/crt-window.png)

## What it does

- Classic Winamp bars or stacked LEDs, with more bars as the window grows
- Themes: Winamp classic, Neon, Conspicuous Technologist, and colors taken from the album art
- CRT mode that once in a long while degausses itself or gets some static, a synthwave grid that the album art sometimes rides in on, code rain, and an adjustable see-through mode
- Shows the artist, title and album, with the album cover and an LED timer. Hover over the cover to see it bigger. Click the timer to switch between time played and time left.
- Karaoke mode, which shows the lyrics under the song title, in time with the song when timed lyrics are available
- MTV mode, which shows the artist, song, album and label in the corner when a song starts, like a music video. The window turns into an old TV set with knobs.
- Plays MP3, WMA, M4A, AAC, FLAC, WAV and OGG files from a simple playlist
- Ignores every other app, so notifications and browser tabs don't move the bars
- Remembers your settings and your playlist

It needs no Spotify login or API key. It reads the audio Windows is already playing, and nothing is recorded or sent anywhere. The two exceptions are karaoke mode and MTV mode, which look songs up online. Both are off until you turn them on.

## What you need

- 64-bit Windows 10 version 2004 or newer, or Windows 11
- The Spotify desktop app (the web player won't work), unless you only want to play your own files
- A graphics driver with OpenGL 3.3 or newer

## Running it

Run `SpotifyViz.exe` and play something. There is nothing to install. The app isn't signed, so Windows may show a warning the first time. Click "More info", then "Run anyway".

## Playing your own music

Drop files or a folder on the window, or right-click and pick "Open files" or "Open folder". That starts a new list. Drop onto the playlist window to add to the list instead. Double-click a song to play it, and press `Delete` to take songs off the list (the files stay where they are). Use `Ctrl` or `Shift` to select several, and drag them to change the order. "Back to Spotify" in the right-click menu switches back.

The list shows how long each song is. In CRT mode it looks like an old game console, with flip switches and a wooden front. The playlist sticks to the visualizer and uses the same theme and see-through setting. It has its own size, so drag its edges to resize it. Drag it away by the empty space at the top to make it float, and drag it back to the top or bottom edge to attach it again. Drag the slider to move around in the song, in Spotify too.

In CRT mode the playlist has an Expert / Novice switch, and the TV in MTV mode has one too. It turns Spotify on and off. Expert plays Spotify. Novice pauses it and goes back to your own playlist.

## Karaoke mode

Press `L` to turn it on or off, for Spotify or your own files. The lyrics come from [LRCLIB](https://lrclib.net), a free site where people submit lyrics, so some songs have none and some timings are a little off. If a song's lyrics aren't timed, there's a small down arrow next to them. Click the lyrics for the next lines, or use the mouse wheel over them to go back or ahead.

While it's on, each song's artist and title are sent to that site to find them. The answers are kept in `%APPDATA%\SpotifyViz\lyrics`, so a song isn't normally looked up twice. Your own files need artist and title tags for this to work.

## MTV mode

Press `M` to turn it on or off. The window becomes an old TV set, and CRT mode comes on with it. Full screen doesn't show the TV. Drag its edges to make it any shape you like, and double-click the TV's body to go back to the standard size. The button below the screen shows and hides the playlist. A few seconds of credits show in the lower left at the start of each song.

The record label comes from your file's tags if it's there. Otherwise the artist and album are sent to [MusicBrainz](https://musicbrainz.org), a free music database, to look it up. Some albums came out on more than one label, so it may not always pick the one you expect, and the site is sometimes too busy to answer. The answers are kept in `%APPDATA%\SpotifyViz\labels`.

## Controls

- Click the bars to pause or resume the song, in Spotify too.
- Drag the middle to move it. Drag an edge or use the mouse wheel to resize it.
- Right-click for the full menu, including the theme picker and the see-through slider.
- `O` open files
- `P` show or hide the playlist
- `Space` play or pause, in Spotify too. `Left` and `Right` go to the previous and next song.
- `T` next theme
- `B` LED style
- `N` song title
- `L` karaoke mode
- `R` code rain
- `G` synthwave grid (bigger sizes only)
- `C` CRT mode
- `M` MTV mode
- `D` sets off a CRT degauss or static right away, instead of waiting for a random one
- `S` see-through
- `+` and `-` bigger and smaller
- `F11` or double-click the picture for full screen, `Esc` to leave it

Settings are saved in `%APPDATA%\SpotifyViz\settings.txt`.

## Building it

Run `build.cmd`. It uses the C# compiler that comes with Windows, so there is nothing to download.

- `SpotifyViz.cs` captures the audio, works out the bars and runs the window
- `Gl.cs` has the OpenGL setup and the shaders
- `Track.cs` gets the song info and album art colors
- `Player.cs` plays music files
- `Playlist.cs` is the playlist window
- `Lyrics.cs` finds lyrics
- `Labels.cs` finds record labels

Not affiliated with Spotify or Winamp.
