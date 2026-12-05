using System;
using System.Runtime.CompilerServices;
using Editor;
using Sandbox;

namespace DawnEngine;

internal static class DawnMountedScenes
{
	private const string MountIdent = "dxmd";
	private static readonly ConditionalWeakTable<Scene, object> FramedScenes = new();
	private static DawnMapOverview _overview;
	private static Scene _overviewScene;

	[EditorEvent.Frame]
	private static void UpdateOverview()
	{
		var session = SceneEditorSession.Active;
		if ( session is not { IsMounted: true, IsPlaying: false } || Game.IsPlaying
			|| session.Scene.Source?.ResourcePath.StartsWith( "mount://dxmd/maps/", StringComparison.OrdinalIgnoreCase ) != true
			|| EditorUtility.Mounting.Get( MountIdent ) is not GameMount { IsMounted: true } mount )
		{
			ClearOverview();
			return;
		}

		using var scope = SceneEditorSession.Scope();
		if ( session.Scene != _overviewScene )
		{
			ClearOverview();
			_overview = DawnMapOverview.Create( session.Scene, mount );
			_overviewScene = session.Scene;
		}
		_overview?.Update( Sandbox.Application.Editor?.Camera );
		if ( _overview?.FrameBounds is { } bounds && !FramedScenes.TryGetValue( session.Scene, out _ ) )
		{
			FramedScenes.GetValue( session.Scene, _ => new object() );
			session.FrameTo( bounds );
		}
	}

	private static void ClearOverview()
	{
		_overview?.Dispose();
		_overview = null;
		_overviewScene = null;
	}
}
