using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace KeyboardCartographer;

/// <summary>
/// The route being inked: the nodes walked so far, and the stroke that joined each to the one before it.
/// One keyboard drawing cursor exists at a time, so one route does.
/// </summary>
internal static class Route
{
	private static readonly AccessTools.FieldRef<NMapScreen, RunState> _runState = AccessTools.FieldRefAccess<NMapScreen, RunState>("_runState");

	private static readonly AccessTools.FieldRef<NMapScreen, Dictionary<MapCoord, NMapPoint>> _nodes = AccessTools.FieldRefAccess<NMapScreen, Dictionary<MapCoord, NMapPoint>>("_mapPointDictionary");

	private static readonly AccessTools.FieldRef<NMapScreen, Vector2> _targetDragPos = AccessTools.FieldRefAccess<NMapScreen, Vector2>("_targetDragPos");

	private static readonly MethodInfo _getRowScrollPos = AccessTools.Method(typeof(NMapScreen), "GetRowScrollPos");

	private static readonly List<MapPoint> _steps = new List<MapPoint>();

	private static readonly List<Line2D> _strokes = new List<Line2D>();

	/// <summary>The node the cursor sits on, and the end of the ink.</summary>
	private static MapPoint Head => _steps[^1];

	public static void Start(NMapScreen screen)
	{
		RunState runState = _runState(screen);
		_steps.Clear();
		_strokes.Clear();
		_steps.Add(runState.CurrentMapPoint ?? runState.Map.StartingMapPoint);
		ScrollToHead(screen);
	}

	public static void Tick(NMapScreen screen, Control cursor)
	{
		if (Input.IsActionJustPressed(MegaInput.up) || Input.IsActionJustPressed(MegaInput.select))
		{
			// Straight ahead: the onward node nearest the head's column.
			MapPoint? next = Head.Children.OrderBy((MapPoint p) => Math.Abs(p.coord.col - Head.coord.col)).ThenBy((MapPoint p) => p.coord.col).FirstOrDefault();
			if (next != null)
			{
				Advance(screen, next);
			}
		}
		int side = (Input.IsActionJustPressed(MegaInput.right) ? 1 : 0) - (Input.IsActionJustPressed(MegaInput.left) ? 1 : 0);
		if (side != 0 && _strokes.Count > 0)
		{
			// Sideways swaps the last step for its neighbour among the nodes the step before it leads to.
			List<MapPoint> row = _steps[^2].Children.OrderBy((MapPoint p) => p.coord.col).ToList();
			int at = row.IndexOf(Head) + side;
			if (at >= 0 && at < row.Count)
			{
				StepBack();
				Advance(screen, row[at]);
			}
		}
		if (Input.IsActionJustPressed(MegaInput.down) && _strokes.Count > 0)
		{
			StepBack();
			ScrollToHead(screen);
		}
		// Every frame, because the map is still easing toward its scroll position under the cursor.
		cursor.GlobalPosition = GlobalCentre(screen, Head);
	}

	private static void Advance(NMapScreen screen, MapPoint next)
	{
		_strokes.Add(Ink(screen, Head, next));
		_steps.Add(next);
		ScrollToHead(screen);
	}

	private static void StepBack()
	{
		// The game has no message that removes one line, so a multiplayer peer keeps seeing this stroke.
		_strokes[^1].QueueFree();
		_strokes.RemoveAt(_strokes.Count - 1);
		_steps.RemoveAt(_steps.Count - 1);
	}

	private static void ScrollToHead(NMapScreen screen)
	{
		float y = (float)_getRowScrollPos.Invoke(screen, new object[1] { Head.coord.row })!;
		_targetDragPos(screen) = new Vector2(0f, y);
	}

	private static Vector2 GlobalCentre(NMapScreen screen, MapPoint point)
	{
		NMapPoint node = _nodes(screen)[point.coord];
		return node.GetGlobalTransform() * node.PivotOffset;
	}

	private static Line2D Ink(NMapScreen screen, MapPoint from, MapPoint to)
	{
		NMapDrawings drawings = screen.Drawings;
		Transform2D toDrawings = drawings.GetGlobalTransform().AffineInverse();
		Vector2 a = toDrawings * GlobalCentre(screen, from);
		Vector2 b = toDrawings * GlobalCentre(screen, to);
		drawings.BeginLineLocal(a, null);
		Line2D stroke = Traverse.Create(drawings).Method("GetDrawingStateForPlayer", RunManager.Instance.NetService.NetId).Field("currentlyDrawingLine").GetValue<Line2D>();
		drawings.UpdateCurrentLinePositionLocal(b);
		drawings.StopLineLocal();
		return stroke;
	}
}

[HarmonyPatch(typeof(NControllerMapDrawingInput), "_Ready")]
internal static class StartRouteWithDrawMode
{
	private static void Postfix(NControllerMapDrawingInput __instance)
	{
		if (__instance.DrawingMode == DrawingMode.Drawing)
		{
			Route.Start(NMapScreen.Instance!);
		}
	}
}

[HarmonyPatch(typeof(NControllerMapDrawingInput), "_Process")]
internal static class SnapCursorToNodes
{
	private static readonly AccessTools.FieldRef<NControllerMapDrawingInput, Control> _cursor = AccessTools.FieldRefAccess<NControllerMapDrawingInput, Control>("_cursor");

	/// <returns>True to run the game's gliding cursor: the eraser, and freehand drawing while Shift is held.</returns>
	private static bool Prefix(NControllerMapDrawingInput __instance)
	{
		if (__instance.DrawingMode != DrawingMode.Drawing || Input.IsKeyPressed(Key.Shift))
		{
			return true;
		}
		NMapScreen screen = NMapScreen.Instance!;
		// Shift let go mid-stroke leaves the game's freehand line open.
		if (screen.Drawings.IsLocalDrawing())
		{
			screen.Drawings.StopLineLocal();
		}
		Route.Tick(screen, _cursor(__instance));
		return false;
	}
}

[HarmonyPatch(typeof(NMapScreen), "_Input")]
internal static class ScrollUnderLegend
{
	private static readonly AccessTools.FieldRef<NMapScreen, Vector2> _targetDragPos = AccessTools.FieldRefAccess<NMapScreen, Vector2>("_targetDragPos");

	private static readonly AccessTools.FieldRef<NMapScreen, float> _controllerScrollAmount = AccessTools.FieldRefAccess<NMapScreen, float>("_controllerScrollAmount");

	/// <summary>
	/// With a legend item focused, a node type stays highlighted and up/down move between legend items, so the game
	/// has no key left for the map. Shift with up/down scrolls it and keeps the focus where it is.
	/// </summary>
	private static void Prefix(NMapScreen __instance, InputEvent inputEvent)
	{
		if (!Input.IsKeyPressed(Key.Shift) || !__instance.IsVisibleInTree() || __instance.GetViewport().GuiGetFocusOwner() is not NMapLegendItem)
		{
			return;
		}
		int direction = (inputEvent.IsActionPressed(MegaInput.up, allowEcho: true) ? 1 : 0) - (inputEvent.IsActionPressed(MegaInput.down, allowEcho: true) ? 1 : 0);
		if (direction != 0)
		{
			_targetDragPos(__instance) += new Vector2(0f, direction * _controllerScrollAmount(__instance));
			// Handled here, before the focus system reads the same press as a move to the next legend item.
			__instance.GetViewport().SetInputAsHandled();
		}
	}
}

[HarmonyPatch(typeof(NMapScreen))]
internal static class DrawModeHotkey
{
	private static readonly MethodInfo _onMapDrawingButtonPressed = AccessTools.Method(typeof(NMapScreen), "OnMapDrawingButtonPressed");

	// One delegate instance, because the hotkey manager removes a binding by owner and action.
	private static readonly Action _toggle = Toggle;

	[HarmonyPostfix]
	[HarmonyPatch("Open")]
	private static void Bind(NMapScreen __instance)
	{
		NHotkeyManager.Instance!.PushHotkeyPressedBinding(MegaInput.peek, __instance, _toggle, 0L);
	}

	[HarmonyPostfix]
	[HarmonyPatch("Close")]
	private static void Unbind(NMapScreen __instance)
	{
		NHotkeyManager.Instance!.RemoveHotkeyPressedBinding(MegaInput.peek, __instance, _toggle);
	}

	private static void Toggle()
	{
		// Under the mouse the handler would start the game's click-to-draw mode, which has its own button.
		if (NControllerManager.Instance!.IsUsingDirectionalNavigation)
		{
			_onMapDrawingButtonPressed.Invoke(NMapScreen.Instance, new object?[1]);
		}
	}
}
