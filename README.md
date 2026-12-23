# Keyboard Cartographer

A Slay the Spire 2 mod that makes the map usable from the keyboard.

The game lets you draw on the map, but in keyboard-only mode that means steering a freehand cursor around with the arrow keys. I wanted to mark a route without reaching for the mouse, so this makes the quill snap to nodes and walk the map's actual paths.

## What it does

**Route drawing that snaps to nodes.** In draw mode the quill starts on your current node, or at the end of the route you've already inked from it.

| Key | What happens |
|---|---|
| up or select | ink a step to the node straight ahead |
| left / right | swap that last step for the node next to it |
| down | undo the last step |
| hold Shift | the game's normal freehand cursor |
| cancel | leave draw mode |

The map scrolls to follow the quill. The ink is the game's own, so it saves with the run and the eraser and clear buttons work on it like any other drawing.

**A tally of the route.** Whenever the map holds a route, a count beside each glyph in the legend shows how many of that node type still lie ahead on it.

**The map follows your plan.** When it's time to pick the next room, the one your ink leads to is already focused, so following the route is one press. The mod reads the route back from the ink itself, so it survives closing the map and reloading the run, and erasing the map clears the plan too.

**Highlighting a node type that stays put.** The number keys 1-6 toggle a highlight for each node type, in the legend's order, and enlarge its legend glyph the way focusing it does. It stays on while you scroll or draw, until you press the same key again or close the map.

**The route with the most of a node type.** While a node type is highlighted, from the legend or a number key, the route ahead that passes through the most of them is lit too. Where routes tie, all of them are lit, and you can take either way at a lit fork without losing any. The light stops at the last node of that type, since any way on from there is as good. It follows the paths drawn on the map, so it doesn't count on Winged Boots.

**Keys for the map's buttons.** While the map is open:

| Key | What happens |
|---|---|
| peek | toggle draw mode |
| discard pile | clear your drawings |
| end turn | copy a screenshot of the map |

These borrow game actions the map has no use for, so they follow whatever you've bound those to. The game's own way into draw mode (drawing tools hotkey, then select on Draw) still works and gets you the same snapping quill.

**Scrolling while a legend item is focused.** With a legend item focused, up and down move between legend items, which leaves no way to scroll. Shift with up/down scrolls the map and keeps the focus where it is.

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
