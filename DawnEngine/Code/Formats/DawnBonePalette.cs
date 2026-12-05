using System;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

/// <summary>Maps Dawn bone IDs onto the engine's 256-slot procedural skinning format.</summary>
internal sealed class DawnBonePalette( int[] originalIndices, int[] slots, int[] originalParents )
{
	public const int Capacity = 256;
	public int[] OriginalIndices { get; } = originalIndices;
	public int[] OriginalParents { get; } = originalParents;

	public byte GetIndex( DawnPrimitive.Skin skin, int influence )
	{
		if ( skin.WeightAt( influence ) == 0 )
			return 0;

		int slot = slots[skin.BoneAt( influence )];
		if ( slot is < 0 or >= Capacity )
			throw new InvalidDataException( "Dawn skin influence has no engine palette slot." );
		return (byte)slot;
	}

	public static DawnBonePalette Create( DawnPrimitive.ModelData model )
	{
		var bones = model.Rig.Bones;
		var selected = new bool[bones.Length];
		if ( bones.Length <= Capacity )
		{
			Array.Fill( selected, true );
		}
		else
		{
			int count = 0;
			foreach ( var section in model.Sections )
			{
				foreach ( var skin in section.Skinning )
				{
					for ( int influence = 0; influence < 4; ++influence )
					{
						if ( skin.WeightAt( influence ) == 0 )
							continue;
						int i = skin.BoneAt( influence );
						if ( selected[i] )
							continue;
						selected[i] = true;
						if ( ++count > Capacity )
							return null;
					}
				}
			}

			// Preserve every ancestor if it fits; otherwise skip only unweighted intermediary bones.
			var closure = new bool[selected.Length];
			selected.AsSpan().CopyTo( closure );
			for ( int i = bones.Length - 1; i >= 0; --i )
			{
				int parent = bones[i].Parent;
				if ( closure[i] && parent >= 0 && !closure[parent] )
				{
					closure[parent] = true;
					++count;
				}
			}
			if ( count <= Capacity )
				selected = closure;
		}

		var map = new int[bones.Length];
		Array.Fill( map, -1 );
		var ordered = new List<int>();
		var parents = new List<int>();
		for ( int i = 0; i < bones.Length; ++i )
		{
			if ( !selected[i] )
				continue;
			int parent = bones[i].Parent;
			while ( parent >= 0 && !selected[parent] )
				parent = bones[parent].Parent;
			map[i] = ordered.Count;
			ordered.Add( i );
			parents.Add( parent );
		}
		return new( ordered.ToArray(), map, parents.ToArray() );
	}

	public static (Numerics.Vector3 Position, Numerics.Quaternion Rotation) GetLocalBind( DawnBoneRig.Bone[] bones, int index, int keptParent )
	{
		var bone = bones[index];
		if ( bone.Parent == keptParent )
			return (bone.Position, bone.Rotation);
		if ( !Numerics.Matrix4x4.Invert( bone.InverseBind, out var global ) )
			throw new InvalidDataException( $"Singular Dawn bind transform for '{bone.Name}'." );
		var local = keptParent >= 0 ? global * bones[keptParent].InverseBind : global;
		if ( !Numerics.Matrix4x4.Decompose( local, out _, out var rotation, out var position ) )
			throw new InvalidDataException( $"Cannot reconstruct Dawn bind transform for '{bone.Name}'." );
		return (position, Numerics.Quaternion.Normalize( rotation ));
	}
}
