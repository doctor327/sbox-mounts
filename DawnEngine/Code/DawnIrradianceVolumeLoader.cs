using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnIrradianceVolumeLoader( string map ) : ResourceLoader<GameMount>
{
	internal static string ResourcePath( string map ) => $"lighting/{map}_irradiance.vtex";

	protected override object Load()
	{
		var district = Host.GetCampaignLayout( map );
		if ( district?.Irradiance is not { } volume )
			throw new InvalidDataException( $"No Dawn irradiance volume found for '{map}'." );

		var source = volume.Source;
		using var resource = DawnHeaderLibrary.OpenResource( source.Archive, source.Library, source.Resource );
		var grid = volume.Grid;
		var pixels = DawnIrradianceGrid.Read( resource, grid, district.Origin );
		return Texture.CreateVolume( grid.Width, grid.Height, grid.Depth * 6, ImageFormat.RGBA16161616F )
			.WithName( Path ).WithStaticUsage().WithData( pixels ).Finish();
	}
}
