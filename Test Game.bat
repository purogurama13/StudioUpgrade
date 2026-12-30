@echo off
title Briksy test game
rem Double click to play the last map tested in Workshop, or drag a .brk file onto this.
"%~dp0HostServer\node.exe" "%~dp0TestGame\test_game.js" %1
if errorlevel 1 pause
