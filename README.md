# Keyboard Cartographer

A Slay the Spire 2 mod that makes the map usable from the keyboard.

The game lets you draw on the map, but in keyboard-only mode that means steering a freehand cursor around with the arrow keys. I wanted to mark a route without reaching for the mouse, so this makes the quill snap to nodes and walk the map's actual paths.

## What it does

**Route drawing that snaps to nodes.** In draw mode the quill starts on your current node.

| Key | What happens |
|---|---|
| up or select | ink a step to the node straight ahead |
| left / right | swap that last step for the node next to it |
| down | undo the last step |
| hold Shift | the game's normal freehand cursor |
| cancel | leave draw mode |

The map scrolls to follow the quill. The ink is the game's own, so it saves with the run and the eraser and clear buttons work on it like any other drawing.

**A direct key for draw mode.** The game's peek key toggles draw mode while the map is open. The game's own way in (drawing tools hotkey, then select on Draw) still works and gets you the same snapping quill.

**Scrolling while a node type is highlighted.** With a legend item focused, up and down move between legend items, which leaves no way to scroll. Shift with up/down scrolls the map and keeps the highlight where it is.

## Install

There's no prebuilt download yet, so for now you build it yourself. You need the .NET SDK and the game installed through Steam.

```sh
dotnet build -t:Install
```

That compiles against your installed copy of the game and copies the mod into the game's `mods` folder. The build file assumes the macOS Steam install path - on Windows or Linux you'll need to change the paths at the top of `keyboard-cartographer.csproj`.

To remove it, delete the `keyboard-cartographer` folder from the game's `mods` folder.

## Things to know

- With any mod loaded, the game keeps your saves in a separate modded area. Your regular profile isn't touched, but it also isn't there until you launch without mods again.
- It's written for keyboard-only mode. I haven't tried it with a controller.
- I've only used it in singleplayer. In multiplayer the ink syncs like any drawing, but an undone step probably stays visible to other players, since the game has no way to tell them one line is gone.
- It was built against the Steam beta branch as of December 2026. It hooks into game internals by name, so a patch that renames them will stop it loading until it's rebuilt.
