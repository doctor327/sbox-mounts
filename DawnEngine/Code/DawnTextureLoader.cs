using System;
using System.Buffers;
using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnTextureLoader( DawnAssetCatalog.Entry entry, int maxDimension = 0 ) : ResourceLoader<GameMount>
{
	internal const string EditorChild = "editor.vtex";
	internal const string OverviewChild = "overview.vtex";
	internal const string DisplayEditorChild = "editor_display.vtex";
	private const int PreviewDimension = 256;
	private const int OverviewDimension = 512;

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = default;
		if ( maxDimension != 0 )
			return null;
		int limit = name.ToLowerInvariant() switch
		{
			EditorChild => PreviewDimension,
			OverviewChild => OverviewDimension,
			DisplayEditorChild => 1024,
			_ => 0
		};
		if ( limit == 0 )
			return null;
		type = ResourceType.Texture;
		return new DawnTextureLoader( entry, limit );
	}

	protected override object Load()
	{
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		var layout = DawnTexture.ReadLayout( stream );
		if ( maxDimension == OverviewDimension && Math.Max( layout.Width, layout.Height ) <= PreviewDimension )
			return Texture.Load( $"mount://{Host.Ident}/{entry.MountPath}/{EditorChild}" );
		if ( maxDimension > 0 )
			layout = layout.LimitResolution( maxDimension );
		var pixels = ArrayPool<byte>.Shared.Rent( layout.PixelBytes );
		try
		{
			layout.ReadPixels( stream, pixels.AsSpan( 0, layout.PixelBytes ) );
			return CreateTexture( layout, pixels );
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( pixels );
		}
	}

	private Texture CreateTexture( DawnTexture layout, byte[] pixels )
	{
		var format = layout.Format switch
		{
			DawnTexture.PixelFormat.Rgba32Float => ImageFormat.RGBA32323232F,
			DawnTexture.PixelFormat.Rgba16Float => ImageFormat.RGBA16161616F,
			DawnTexture.PixelFormat.Rgba8 => ImageFormat.RGBA8888,
			DawnTexture.PixelFormat.Rg16Unorm => ImageFormat.RG1616,
			DawnTexture.PixelFormat.Scalar8 => ImageFormat.LINEAR_I8,
			DawnTexture.PixelFormat.Bc1 => ImageFormat.DXT1_ONEBITALPHA,
			DawnTexture.PixelFormat.Bc3 => ImageFormat.DXT5,
			DawnTexture.PixelFormat.Bc4 => ImageFormat.ATI1N,
			DawnTexture.PixelFormat.Bc5 => ImageFormat.ATI2N,
			DawnTexture.PixelFormat.Bc6H => ImageFormat.BC6H,
			DawnTexture.PixelFormat.Bc7 => ImageFormat.BC7,
			_ => throw new InvalidDataException( $"Unsupported texture format for '{Path}'." )
		};

		var texture = layout.SurfaceCount switch
		{
			1 => new Texture2DBuilder()
				.WithName( Path )
				.WithSize( layout.Width, layout.Height )
				.WithFormat( format )
				.WithMips( layout.MipCount )
				.WithData( pixels, layout.PixelBytes )
				.WithStaticUsage()
				.Finish(),
			_ when layout.IsCube => new TextureCubeBuilder()
				.WithName( Path )
				.WithSize( layout.Width, layout.Height )
				.WithFormat( format )
				.WithMips( layout.MipCount )
				.WithData( pixels, layout.PixelBytes )
				.WithStaticUsage()
				.Finish(),
			_ => new TextureArrayBuilder()
				.WithName( Path )
				.WithSize( layout.Width, layout.Height )
				.WithCount( layout.SurfaceCount )
				.WithFormat( format )
				.WithMips( layout.MipCount )
				.WithData( pixels, layout.PixelBytes )
				.WithStaticUsage()
				.Finish()
		};

		if ( texture is null || !texture.IsValid || texture.IsError )
			throw new InvalidDataException( $"Unable to create Dawn texture '{Path}'." );

		return texture;
	}
}
