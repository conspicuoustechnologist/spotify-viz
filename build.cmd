@echo off
cd /d "%~dp0"
set F=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set M=%WINDIR%\System32\WinMetadata
set OUT=%~1
if "%OUT%"=="" set OUT=SpotifyViz.exe
"%F%\csc.exe" /nologo /optimize /platform:x64 /target:winexe /out:%OUT% /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:"%F%\System.Runtime.dll" /r:"%F%\System.Runtime.InteropServices.WindowsRuntime.dll" /r:"%M%\Windows.Foundation.winmd" /r:"%M%\Windows.Media.winmd" /r:"%M%\Windows.Storage.winmd" SpotifyViz.cs Gl.cs Track.cs Player.cs Playlist.cs Lyrics.cs Labels.cs
