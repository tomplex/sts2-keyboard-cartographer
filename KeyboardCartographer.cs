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
/// The ink is the route. A stroke this mod draws runs from one node's centre to the next, so which steps are
/// planned is read back from the player's own lines: nothing is stored beside them, and a route survives leaving
/// draw mode, closing the map and reloading the run exactly as far as its ink does.
/// </summary>
internal static class Ink
{
	// The game keeps a line's points at half the drawing layer's scale, and rounds them through a save.
	private const float _pointScale = 0.5f;

	private const float _matchDistance = 4f;

	public static readonly AccessTools.FieldRef<NMapScreen, RunState> RunStateOf = AccessTools.FieldRefAccess<NMapScreen, RunState>("_runState");

	public static readonly AccessTools.FieldRef<NMapScreen, Dictionary<MapCoord, NMapPoint>> NodesOf = AccessTools.FieldRefAccess<NMapScreen, Dictionary<MapCoord, NMapPoint>>("_mapPointDictionary");

	/// <summary>Where a route starts: the room the run is in, or the act's first point before any room.</summary>
	public static MapPoint Origin(NMapScreen screen)
	{
		RunState runState = RunStateOf(screen);
		return runState.CurrentMapPoint ?? runState.Map.StartingMapPoint;
	}

	public static Vector2 GlobalCentre(NMapScreen screen, MapPoint point)
	{
		NMapPoint node = NodesOf(screen)[point.coord];
		return node.GetGlobalTransform() * node.PivotOffset;
	}

	public static Line2D Draw(NMapScreen screen, MapPoint from, MapPoint to)
	{
		NMapDrawings drawings = screen.Drawings;
		drawings.BeginLineLocal(DrawingPosition(screen, from), null);
		Line2D stroke = LocalState(drawings).Field("currentlyDrawingLine").GetValue<Line2D>();
		drawings.UpdateCurrentLinePositionLocal(DrawingPosition(screen, to));
		drawings.StopLineLocal();
		return stroke;
	}

	/// <summary>The stroke from one node to another, if the player's ink holds one.</summary>
	public static Line2D? Find(NMapScreen screen, MapPoint from, MapPoint to)
	{
		Vector2 start = DrawingPosition(screen, from) * _pointScale;
		Vector2 end = DrawingPosition(screen, to) * _pointScale;
		SubViewport viewport = LocalState(screen.Drawings).Field("drawViewport").GetValue<SubViewport>();
		return viewport.GetChildren().OfType<Line2D>().LastOrDefault((Line2D line) => !line.IsQueuedForDeletion() && line.GetPointCount() >= 2 && line.GetPointPosition(0).DistanceTo(start) < _matchDistance && line.GetPointPosition(line.GetPointCount() - 1).DistanceTo(end) < _matchDistance);
	}

	/// <summary>The inked steps from the origin onward, in order.</summary>
	public static List<(MapPoint Point, Line2D Stroke)> Route(NMapScreen screen)
	{
		List<(MapPoint Point, Line2D Stroke)> route = new List<(MapPoint Point, Line2D Stroke)>();
		MapPoint head = Origin(screen);
		while (Next(screen, head) is var (point, stroke))
		{
			route.Add((point, stroke));
			head = point;
		}
		return route;
	}

	/// <summary>The inked step onward from a node, leftmost first where the ink forks.</summary>
	public static (MapPoint Point, Line2D Stroke)? Next(NMapScreen screen, MapPoint from)
	{
		foreach (MapPoint child in from.Children.OrderBy((MapPoint p) => p.coord.col))
		{
			Line2D? stroke = Find(screen, from, child);
			if (stroke != null)
			{
				return (child, stroke);
			}
		}
		return null;
	}

	private static Vector2 DrawingPosition(NMapScreen screen, MapPoint point)
	{
		return screen.Drawings.GetGlobalTransform().AffineInverse() * GlobalCentre(screen, point);
	}

	private static Traverse LocalState(NMapDrawings drawings)
	{
		return Traverse.Create(drawings).Method("GetDrawingStateForPlayer", RunManager.Instance.NetService.NetId);
	}
}

/// <summary>
/// The route under the quill while draw mode is up: the nodes walked from the origin, and the stroke that joined
/// each to the one before it. One keyboard drawing cursor exists at a time, so one route does.
/// </summary>
internal static class Route
{
	private static readonly AccessTools.FieldRef<NMapScreen, Vector2> _targetDragPos = AccessTools.FieldRefAccess<NMapScreen, Vector2>("_targetDragPos");

	private static readonly MethodInfo _getRowScrollPos = AccessTools.Method(typeof(NMapScreen), "GetRowScrollPos");

	private static readonly List<MapPoint> _steps = new List<MapPoint>();

	private static readonly List<Line2D> _strokes = new List<Line2D>();

	/// <summary>The node the cursor sits on, and the end of the ink.</summary>
	private static MapPoint Head => _steps[^1];

	/// <summary>Picks the route up from the ink already on the map, so the quill starts where the plan ends.</summary>
	public static void Start(NMapScreen screen)
	{
		_steps.Clear();
		_strokes.Clear();
		_steps.Add(Ink.Origin(screen));
		foreach ((MapPoint point, Line2D stroke) in Ink.Route(screen))
		{
			_strokes.Add(stroke);
			_steps.Add(point);
		}
		Changed(screen);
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
			Changed(screen);
		}
		// Every frame, because the map is still easing toward its scroll position under the cursor.
		cursor.GlobalPosition = Ink.GlobalCentre(screen, Head);
	}

	private static void Advance(NMapScreen screen, MapPoint next)
	{
		_strokes.Add(Ink.Draw(screen, Head, next));
		_steps.Add(next);
		Changed(screen);
	}

	private static void StepBack()
	{
		// The game has no message that removes one line, so a multiplayer peer keeps seeing this stroke.
		_strokes[^1].QueueFree();
		_strokes.RemoveAt(_strokes.Count - 1);
		_steps.RemoveAt(_steps.Count - 1);
	}

	private static void Changed(NMapScreen screen)
	{
		float y = (float)_getRowScrollPos.Invoke(screen, new object[1] { Head.coord.row })!;
		_targetDragPos(screen) = new Vector2(0f, y);
		// The quill's own route, not the ink's first reading of it, which can differ where older ink forks.
		Tally.Show(screen, _steps.Skip(1));
	}
}

/// <summary>
/// A count beside each legend glyph of how many nodes of that type the route passes through, shown whenever the
/// map holds a route. The room the run is already in is not counted: the route is what lies ahead.
/// </summary>
[HarmonyPatch(typeof(NMapScreen))]
internal static class Tally
{
	// A count sits in the parchment's margin, right-aligned against its legend glyph.
	private const float _width = 64f;

	// Negative: the glyph's box is wider than its art, and the count belongs midway between art and parchment edge.
	private const float _gap = -6f;

	private static readonly List<(Label Label, MapPointType Type)> _counts = new List<(Label Label, MapPointType Type)>();

	public static void Show(NMapScreen screen, IEnumerable<MapPoint> route)
	{
		List<MapPoint> steps = route.ToList();
		foreach ((Label label, MapPointType type) in Counts(screen))
		{
			label.Visible = steps.Count > 0;
			label.Text = steps.Count((MapPoint p) => p.PointType == type).ToString();
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch("Open")]
	private static void OnOpen(NMapScreen __instance)
	{
		ReadFromInk(__instance);
	}

	[HarmonyPostfix]
	[HarmonyPatch("OnClearMapDrawingButtonPressed")]
	private static void OnClear(NMapScreen __instance)
	{
		ReadFromInk(__instance);
	}

	private static void ReadFromInk(NMapScreen screen)
	{
		Show(screen, Ink.Route(screen).Select(((MapPoint Point, Line2D Stroke) step) => step.Point));
	}

	/// <summary>The count labels, made once for a map screen's legend and kept with it.</summary>
	private static List<(Label Label, MapPointType Type)> Counts(NMapScreen screen)
	{
		if (_counts.Count > 0 && GodotObject.IsInstanceValid(_counts[0].Label) && screen.IsAncestorOf(_counts[0].Label))
		{
			return _counts;
		}
		_counts.Clear();
		foreach ((NMapLegendItem item, MapPointType type) in Legend.Items(screen))
		{
			Label name = item.GetNode<Label>("MegaLabel");
			Control icon = item.GetNode<Control>("Icon");
			// A copy of the item's own label, so the count wears the legend's font, colour and shadow.
			Label count = (Label)name.Duplicate();
			count.MouseFilter = Control.MouseFilterEnum.Ignore;
			count.CustomMinimumSize = Vector2.Zero;
			count.HorizontalAlignment = HorizontalAlignment.Right;
			// A digit before the box is sized: a label is never narrower than its text, and the copy's is the name.
			count.Text = "0";
			item.AddChild(count);
			count.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
			count.Size = new Vector2(_width, name.Size.Y);
			count.Position = new Vector2(icon.Position.X - _width - _gap, name.Position.Y);
			_counts.Add((count, type));
		}
		return _counts;
	}
}

internal static class Legend
{
	private static readonly AccessTools.FieldRef<NMapScreen, Control> _legendItems = AccessTools.FieldRefAccess<NMapScreen, Control>("_legendItems");

	private static readonly AccessTools.FieldRef<NMapLegendItem, MapPointType> _pointType = AccessTools.FieldRefAccess<NMapLegendItem, MapPointType>("_pointType");

	/// <summary>The legend's rows, top to bottom, each with the node type it stands for.</summary>
	public static List<(NMapLegendItem Item, MapPointType Type)> Items(NMapScreen screen)
	{
		return _legendItems(screen).GetChildren().OfType<NMapLegendItem>().Select((NMapLegendItem item) => (item, _pointType(item))).ToList();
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

[HarmonyPatch(typeof(NMapScreen), "DefaultFocusedControl", MethodType.Getter)]
internal static class FocusTheInkedStep
{
	/// <summary>
	/// The game opens the map with the first room it can travel to focused. Where the ink leads onward from the
	/// current room to one of those rooms, that one is focused instead, so following the plan is one press.
	/// </summary>
	private static void Postfix(NMapScreen __instance, ref Control __result)
	{
		if (__result is NMapPoint && Ink.Next(__instance, Ink.Origin(__instance)) is var (point, _))
		{
			NMapPoint node = Ink.NodesOf(__instance)[point.coord];
			if (node.IsEnabled)
			{
				__result = node;
			}
		}
	}
}

/// <summary>
/// A node type highlighted from the number keys, in the legend's own order, and kept until the same key or the
/// map closing clears it. The legend's highlight lasts only while a legend item holds the focus, which draw mode
/// and scrolling both take away.
/// </summary>
[HarmonyPatch]
internal static class StickyHighlight
{
	private static readonly StringName[] _keys = { MegaInput.selectCard1, MegaInput.selectCard2, MegaInput.selectCard3, MegaInput.selectCard4, MegaInput.selectCard5, MegaInput.selectCard6 };

	private static readonly AccessTools.FieldRef<NMapLegendItem, Tween?> _scaleDownTween = AccessTools.FieldRefAccess<NMapLegendItem, Tween?>("_scaleDownTween");

	private static MapPointType _held = MapPointType.Unassigned;

	/// <summary>
	/// Lights the held type's nodes and enlarges its legend glyph, as focusing that legend item does. A glyph under
	/// the focus is the game's to size.
	/// </summary>
	private static void Show(NMapScreen screen)
	{
		screen.HighlightPointType(_held);
		foreach ((NMapLegendItem item, MapPointType type) in Legend.Items(screen))
		{
			if (type == _held || !item.HasFocus())
			{
				_scaleDownTween(item)?.Kill();
				item.GetNode<Control>("Icon").Scale = (type == _held) ? AccessTools.StaticFieldRefAccess<NMapLegendItem, Vector2>("_hoverScale") : Vector2.One;
			}
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(typeof(NMapScreen), "_Input")]
	private static void Toggle(NMapScreen __instance, InputEvent inputEvent)
	{
		if (!__instance.IsOpen || !__instance.IsVisibleInTree())
		{
			return;
		}
		List<(NMapLegendItem Item, MapPointType Type)> legend = Legend.Items(__instance);
		for (int i = 0; i < _keys.Length && i < legend.Count; i++)
		{
			if (inputEvent.IsActionPressed(_keys[i]))
			{
				MapPointType type = legend[i].Type;
				_held = (_held == type) ? MapPointType.Unassigned : type;
				Show(__instance);
				__instance.GetViewport().SetInputAsHandled();
			}
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(NMapLegendItem), "OnUnfocus")]
	private static void KeepAfterLegend()
	{
		// Leaving a legend item clears every highlight and shrinks its glyph, the held one included.
		if (_held != MapPointType.Unassigned)
		{
			Show(NMapScreen.Instance!);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch(typeof(NMapScreen), "Close")]
	private static void Release(NMapScreen __instance)
	{
		if (_held != MapPointType.Unassigned)
		{
			_held = MapPointType.Unassigned;
			Show(__instance);
		}
	}
}

/// <summary>
/// The way ahead through the most nodes of the highlighted type, lit under the map's path dots for as long as the
/// highlight lasts, whether the legend or a number key holds it.
/// </summary>
[HarmonyPatch(typeof(NMapScreen), "HighlightPointType")]
internal static class RichestRoute
{
	private const float _width = 14f;

	private static readonly AccessTools.FieldRef<NMapScreen, Control> _pathsContainer = AccessTools.FieldRefAccess<NMapScreen, Control>("_pathsContainer");

	private static readonly List<Line2D> _bands = new List<Line2D>();

	private static void Postfix(NMapScreen __instance, MapPointType pointType)
	{
		// The game frees everything under the paths container when it lays out a new map.
		foreach (Line2D band in _bands.Where(GodotObject.IsInstanceValid))
		{
			band.QueueFree();
		}
		_bands.Clear();
		if (pointType == MapPointType.Unassigned)
		{
			return;
		}
		Control paths = _pathsContainer(__instance);
		Transform2D toPaths = paths.GetGlobalTransform().AffineInverse();
		foreach ((MapPoint from, MapPoint to) in Steps(Ink.Origin(__instance), pointType))
		{
			// White, as the game lights the nodes themselves.
			Line2D band = new Line2D { Width = _width, DefaultColor = Colors.White, Antialiased = true };
			band.AddPoint(toPaths * Ink.GlobalCentre(__instance, from));
			band.AddPoint(toPaths * Ink.GlobalCentre(__instance, to));
			paths.AddChild(band);
			paths.MoveChild(band, 0);
			_bands.Add(band);
		}
	}

	/// <summary>
	/// Every step that lies on some route with the most nodes of a type, so that where routes tie, either way at a
	/// lit fork still reaches the most. Steps past a route's last such node are left out: from there any way will do.
	/// </summary>
	public static List<(MapPoint From, MapPoint To)> Steps(MapPoint origin, MapPointType type)
	{
		Dictionary<MapPoint, int> most = new Dictionary<MapPoint, int>();
		// The most nodes of the type from a point onward, the point itself included.
		int Most(MapPoint point)
		{
			if (!most.TryGetValue(point, out int count))
			{
				count = (point.PointType == type ? 1 : 0) + point.Children.Select(Most).DefaultIfEmpty().Max();
				most[point] = count;
			}
			return count;
		}
		List<(MapPoint From, MapPoint To)> steps = new List<(MapPoint From, MapPoint To)>();
		HashSet<MapPoint> reached = new HashSet<MapPoint> { origin };
		Queue<MapPoint> open = new Queue<MapPoint>(reached);
		while (open.TryDequeue(out MapPoint? from))
		{
			int best = from.Children.Select(Most).DefaultIfEmpty().Max();
			foreach (MapPoint to in from.Children.Where((MapPoint p) => best > 0 && Most(p) == best))
			{
				steps.Add((from, to));
				if (reached.Add(to))
				{
					open.Enqueue(to);
				}
			}
		}
		return steps;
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

/// <summary>
/// Keys for what the map screen only offers as buttons, bound while the map is open. A binding pushed here
/// outranks whatever the same action does elsewhere, so each borrows an action the map has no use for.
/// </summary>
[HarmonyPatch(typeof(NMapScreen))]
internal static class MapHotkeys
{
	private static readonly MethodInfo _onMapDrawingButtonPressed = AccessTools.Method(typeof(NMapScreen), "OnMapDrawingButtonPressed");

	private static readonly MethodInfo _onClearMapDrawingButtonPressed = AccessTools.Method(typeof(NMapScreen), "OnClearMapDrawingButtonPressed");

	private static readonly MethodInfo _shareButtonOnRelease = AccessTools.Method(typeof(NMapShareButton), "OnRelease");

	private static readonly AccessTools.FieldRef<NMapScreen, NMapShareButton> _shareButton = AccessTools.FieldRefAccess<NMapScreen, NMapShareButton>("_shareButton");

	// One delegate instance each, because the hotkey manager removes a binding by owner and action.
	private static readonly (StringName Hotkey, Action Action)[] _bindings =
	{
		(MegaInput.peek, () => _onMapDrawingButtonPressed.Invoke(NMapScreen.Instance, new object?[1])),
		(MegaInput.viewDiscardPile, () => _onClearMapDrawingButtonPressed.Invoke(NMapScreen.Instance, new object?[1])),
		(MegaInput.endTurn, () => _shareButtonOnRelease.Invoke(_shareButton(NMapScreen.Instance!), null))
	};

	private static readonly (StringName Hotkey, Action Action)[] _guarded = _bindings.Select(((StringName Hotkey, Action Action) b) => (b.Hotkey, (Action)(() => IfKeyboard(b.Action)))).ToArray();

	[HarmonyPostfix]
	[HarmonyPatch("Open")]
	private static void Bind(NMapScreen __instance)
	{
		foreach ((StringName hotkey, Action action) in _guarded)
		{
			NHotkeyManager.Instance!.PushHotkeyPressedBinding(hotkey, __instance, action, 0L);
		}
	}

	[HarmonyPostfix]
	[HarmonyPatch("Close")]
	private static void Unbind(NMapScreen __instance)
	{
		foreach ((StringName hotkey, Action action) in _guarded)
		{
			NHotkeyManager.Instance!.RemoveHotkeyPressedBinding(hotkey, __instance, action);
		}
	}

	private static void IfKeyboard(Action action)
	{
		// Under the mouse every one of these already has a button, and its keys mean other things.
		if (NControllerManager.Instance!.IsUsingDirectionalNavigation)
		{
			action();
		}
	}
}
