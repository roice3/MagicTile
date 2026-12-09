namespace MagicTile
{
	using R3.Core;
	using R3.Geometry;
	using R3.Math;
	using System.Collections.Generic;
	using System.Linq;

	using StickerList = System.Collections.Generic.List<Sticker>;

	/// <summary>
	/// This is used to collate together TwistData which is identified with each other.
	/// </summary>
	public class IdentifiedTwistData
	{
		public IdentifiedTwistData()
		{
			TwistDataForDrawing = new List<TwistData>();
			TwistDataForStateCalcs = new List<TwistData>();
		}

		/// <summary>
		/// This is the index of ourselves in the main list of all twist data in the puzzle.
		/// </summary>
		public int Index { get; set; }

		public List<TwistData> TwistDataForDrawing { get; set; }
		public List<TwistData> TwistDataForStateCalcs { get; set; }

		public int Order
		{
			get
			{
				return TwistDataForStateCalcs.First().Order;
			}
		}

		public Cell[] AffectedMasterCells
		{
			get
			{
				if( m_affectedMasterCells != null )
					return m_affectedMasterCells;

				List<Cell> result = new List<Cell>();
				foreach( TwistData twistData in this.TwistDataForStateCalcs )
				foreach( Cell master in twistData.AffectedMasterCells.Keys )
					result.Add( master );

				m_affectedMasterCells = result.Distinct().ToArray();
				return m_affectedMasterCells;
			}
		}
		private Cell[] m_affectedMasterCells;

		public void StartTwist( int slicemask, bool sphericalPuzzle )
		{
			SetTwistingOnStickers( slicemask, sphericalPuzzle, twisting: true );
		}

		public void EndTwist( int slicemask, bool sphericalPuzzle )
		{
			SetTwistingOnStickers( slicemask, sphericalPuzzle, twisting: false );
		}

		private void SetTwistingOnStickers( int slicemask, bool sphericalPuzzle, bool twisting )
		{
			List<TwistData> collection = sphericalPuzzle ?
				this.TwistDataForDrawing :
				this.TwistDataForStateCalcs;

			foreach( TwistData twistData in collection )
			foreach( StickerList stickerList in twistData.AffectedStickersForSliceMask( slicemask ) )
			foreach( Sticker sticker in stickerList )
				sticker.Twisting = twisting;
		}
	}

	public enum ElementType
	{
		Face,
		Edge,
		Vertex,
		Geodesic
	}

	/// <summary>
	/// Class to hold all data we need cached to perform a twist.
	/// </summary>
	public class TwistData
	{
		/// <summary>
		/// The type of twist.
		/// </summary>
		public ElementType TwistType { get; set; }

		/// <summary>
		/// The (non-euclidean) center of the twist.
		/// </summary>
		public Vector3D Center { get; set; }

		/// <summary>
		/// The order of the twist.
		/// </summary>
		public int Order { get; set; }
		
		/// <summary>
		/// Whether we need to reverse the twist (for non-orientable puzzles).
		/// </summary>
		public bool Reverse { get; set; }

		/// <summary>
		/// The cocentric slicing circles that can be involved in the twist.
		/// </summary>
		public CircleNE[] Circles { get; set; }

		/// <summary>
		/// For a systolic puzzle, twisting will be based on a pair of pants.
		/// null by default.
		/// </summary>
		public Pants Pants { get; set; }

		/// <summary>
		/// For a geodesic puzzle, the oriented axis we translate along.
		/// The orientation is canonical for the surface geodesic (the same for all identified twist data),
		/// so twists can be stored without reference to which side of the geodesic the user clicked on.
		/// null by default.
		/// </summary>
		public GeodesicAxis Axis { get; set; }

		/// <summary>
		/// Easy check for geodesic mode.
		/// </summary>
		public bool Geodesic { get { return Axis != null; } }

		/// <summary>
		/// For geodesic twists, the signed offsets of our cuts from the axis (positive is left),
		/// sorted from left to right. The Circles array holds the matching cuts, in the same order.
		/// Slice k (1-based) is the strip between cuts k-1 and k (0-based).
		/// </summary>
		public double[] GeodesicOffsets { get; set; }

		/// <summary>
		/// For geodesic twists, the length of the closed geodesic on the surface.
		/// A full "rotation" of 2*pi translates by this length.
		/// </summary>
		public double GeodesicLength { get; set; }

		/// <summary>
		/// For geodesic twists, the largest spacing between twist data centers along a geodesic.
		/// Every point of a lift is within half this of some twist data center on it.
		/// </summary>
		public double GeodesicSpacing { get; set; }

		/// <summary>
		/// For geodesic twists, the shortest translation along the geodesic that is a symmetry of the tiling.
		/// A twist translates by this much.
		/// </summary>
		public double GeodesicTranslation { get; set; }

		/// <summary>
		/// For mirror-line geodesic twists, used while building.
		/// Each twist data sits at the midpoint of one side of a characteristic triangle (a half-edge, face center to edge midpoint, or face center to vertex),
		/// oriented away from the vertex or face center. Each such side lies on exactly one mirror line.
		/// The side is identified logically by its type and the logical elements it touches.
		/// </summary>
		public GeodesicFamily GeodesicSideType { get; set; }
		public double GeodesicSideLength { get; set; }
		public Vector3D? GeodesicKeyEdgeMid { get; set; }
		public Vector3D? GeodesicKeyVertex { get; set; }
		public Vector3D? GeodesicKeyEdgeEnd { get; set; }
		public Vector3D? GeodesicKeyEdgeMid2 { get; set; }

		/// <summary>
		/// For geodesic twists, a distance no sticker extends from its center (we use the tile diameter).
		/// </summary>
		public double GeodesicMargin { get; set; }

		/// <summary>
		/// For geodesic twists, used while building: the midpoints of the two edges of the corner we cut
		/// (the one our axis comes from, and the one it heads into, as originally oriented).
		/// </summary>
		public Vector3D GeodesicEdgeMidBack { get; set; }
		public Vector3D GeodesicEdgeMidFront { get; set; }

		/// <summary>
		/// For geodesic twists, used while building: the index of the logical face corner we cut.
		/// </summary>
		public int GeodesicCornerId { get; set; } = -1;

		/// <summary>
		/// Reverse the orientation of our geodesic axis.
		/// This reverses the order of slices as well.
		/// </summary>
		public void FlipGeodesic()
		{
			Axis = Axis.Flipped();
			GeodesicOffsets = GeodesicOffsets.Reverse().Select( o => -o ).ToArray();
			Circles = Circles.Reverse().ToArray();
		}

		/// <summary>
		/// Maps a slicemask between the two sides of a geodesic (slice i becomes slice n+1-i).
		/// </summary>
		public static int ReverseGeodesicSliceMask( int mask, int numSlices )
		{
			int result = 0;
			foreach( int slice in SliceMask.MaskToSlices( mask ) )
			{
				if( slice < 1 || slice > numSlices )
					continue;
				result |= SliceMask.SliceToMask( numSlices + 1 - slice );
			}
			return result;
		}

		/// <summary>
		/// Easy check for systolic mode.
		/// </summary>
		private bool Systolic { get { return Pants != null; } }

		/// <summary>
		/// Easy check for earthquake mode.
		/// </summary>
		private bool Earthquake { get { return Pants != null && Circles.Length == 3; } }

		/// <summary>
		/// Slice -> Circles mapping.
		/// </summary>
		public CircleNE[] CirclesForSystolicSlice( int slice )
		{
			switch( slice )
			{
				case 1:
					return Circles.Skip( 2 ).Take( 2 ).ToArray();
				case 2:
					return Circles.Skip( 4 ).Take( 2 ).ToArray();
				case 3:
					return Circles.Skip( 0 ).Take( 2 ).ToArray();
				case -1:
					break;
				default:
					System.Diagnostics.Debug.Assert( false );
					break;
			}

			return new CircleNE[] { };
		}

		/// <summary>
		/// Grabs all the circles the apply to a given slicemask.
		/// </summary>
		public CircleNE[] CirclesForSliceMask( int mask )
		{
			// For earthquake puzzles, return all 3 circles for now.
			if( Earthquake )
				return Circles;

			// For geodesic puzzles, return the cuts bounding the selected strips.
			if( Geodesic )
			{
				List<int> cutIndices = new List<int>();
				foreach( int slice in SliceMask.MaskToSlices( mask ) )
				{
					if( slice < 1 || slice > NumSlices )
						continue;
					cutIndices.Add( slice - 1 );
					cutIndices.Add( slice );
				}
				return cutIndices.Distinct().OrderBy( i => i ).Select( i => Circles[i] ).ToArray();
			}

			// For systolic puzzles, return the relevant slice.
			// NOTE: I did consider all 3 edges of the pants twisting every time too.
			//		 That could be yet a different kind of puzzle (there are tradeoffs)
			if( Systolic )
			{
				int slice = SliceMask.MaskToSlice( mask );
				return CirclesForSystolicSlice( slice );
			}

			int count = this.Circles.Length;
			List<int> indexes = new List<int>();
			foreach( int slice in SliceMask.MaskToSlices( mask ) )
			{
				if( slice > NumSlices )
					continue;

				int index1 = slice - 2;
				if( index1 >= 0 && index1 < count )
					indexes.Add( index1 );

				int index2 = slice - 1;
				if( index2 >= 0 && index2 < count )
					indexes.Add( index2 );
			}

			indexes = indexes.Distinct().ToList();
			indexes.Sort();
			List<CircleNE> result = new List<CircleNE>();
			foreach( int i in indexes )
				result.Add( this.Circles[i] );
			return result.ToArray();
		}

		/// <summary>
		/// The number of slices, which may not be the same as the number of circles.
		/// </summary>
		public int NumSlices 
		{ 
			get 
			{
				// Unless we explicitely set this (which we do for spherical puzzles),
				// it is just the number of circles.
				if( -1 == m_numSlices )
					return this.Circles.Length;
				return m_numSlices;
			}
			set
			{
				m_numSlices = value;
			}
		}
		private int m_numSlices = -1;

		/// <summary>
		/// The number of slices, excluding antipodal slices.
		/// This is here to help with the GAP script output functionality.
		/// </summary>
		public int NumSlicesNoOpp { get; set; }

		/// <summary>
		/// Affected Stickers.  The index of the outer list is the slice.
		/// </summary>
		private List<StickerList> AffectedStickers { get; set; }

		/// <summary>
		/// The affected stickers for a particular slice mask.
		/// There is one sticker list per slice.
		/// </summary>
		public List<StickerList> AffectedStickersForSliceMask( int mask )
		{
			// We need the full list for earthquake.
			if( Earthquake )
				return AffectedStickers;

			List<StickerList> result = new List<StickerList>();

			// Systolic handling.
			// This may change in the future if we want to support systolics with multiple slices
			// (at this point the "slices" are representing the 3 different directions.
			if( Systolic )
			{
				int sliceInQuotesButReallyDirection = SliceMask.MaskToSlice( mask );
				result.Add( AffectedStickers[sliceInQuotesButReallyDirection-1] );
				return result;
			}

			foreach( int slice in SliceMask.MaskToSlices( mask ) )
			{
				if( slice > AffectedStickers.Count )
					continue;
				result.Add( AffectedStickers[slice-1] );
			}
			return result;
		}

		/// <summary>
		/// A list of master cells that should get invalidated when this twist happens.
		/// </summary>
		public Dictionary<Cell, bool> AffectedMasterCells { get; set; }

		/// <summary>
		/// A reference to all the other twist data associated with us.
		/// </summary>
		public IdentifiedTwistData IdentifiedTwistData { get; set; }

		/// <summary>
		/// Helper to check if we will affect a cell.
		/// </summary>
		public bool WillAffectCell( Cell cell, bool sphericalPuzzle )
		{
			if( Earthquake )
			{
				if( Pants.TestCircle.HasVertexInside( cell.Boundary ) )
					return true;

				for( int i=0; i<3; i++ )
				{
					CircleNE c = Pants.TestCircle.Clone();
					c.Reflect( Pants.Hexagon.Segments[i * 2] );
					if( c.HasVertexInside( cell.Boundary ) )
						return true;
				}

				return false;
			}

			if( Systolic )
			{
				foreach( CircleNE circleNE in this.Circles )
				{
					if( circleNE.Intersects( cell.Boundary ) )
						return true;
				}

				return false;
			}

			if( Geodesic )
				return GeodesicWillAffectCell( cell );

			foreach( CircleNE circleNE in this.Circles )
			{
				bool inside = sphericalPuzzle ?
					circleNE.IsPointInsideNE( cell.Center ) :
					circleNE.IsPointInsideFast( cell.Center );

				if( inside ||
					circleNE.Intersects( cell.Boundary ) )
					return true;
			}

			return false;
		}

		/// <summary>
		/// Whether any part of a cell is within our outermost cuts.
		/// This only needs to be conservative (it is fine to say yes to a few extra cells).
		/// </summary>
		private bool GeodesicWillAffectCell( Cell cell )
		{
			double max = GeodesicOffsets.First();
			double min = GeodesicOffsets.Last();
			double slop = 0.05;

			// Quick rejection. Every point of a cell is within half the margin (the tile circumradius) of its center.
			double centerDist = Axis.SignedDistance( cell.Center );
			if( centerDist > max + GeodesicMargin / 2 + slop || centerDist < min - GeodesicMargin / 2 - slop )
				return false;

			bool anyLeft = false, anyRight = false;
			System.Func<Vector3D, bool> check = v =>
			{
				double d = Axis.SignedDistance( v );
				if( d <= max + slop && d >= min - slop )
					return true;
				if( d > max )
					anyLeft = true;
				else
					anyRight = true;
				return anyLeft && anyRight;		// We straddle the whole band.
			};

			if( check( cell.Center ) )
				return true;
			foreach( Segment seg in cell.Boundary.Segments )
			foreach( Vector3D v in seg.Subdivide( 8 ) )
			{
				if( check( v ) )
					return true;
			}

			return false;
		}

		/// <summary>
		/// Helper to check if we will affect a master, and cache in our list if so.
		/// </summary>
		public void WillAffectMaster( Cell master, bool sphericalPuzzle )
		{
			if( AffectedMasterCells == null )
				AffectedMasterCells = new Dictionary<Cell, bool>();

			if( WillAffectCell( master, sphericalPuzzle ) )
				AffectedMasterCells[master] = true;
		}

		/// <summary>
		/// Helper to check if we will affect a sticker, and cache in our list if so.
		/// </summary>
		public void WillAffectSticker( Sticker sticker, bool sphericalPuzzle )
		{
			if( AffectedStickers == null )
			{
				AffectedStickers = new List<StickerList>();
				for( int slice=0; slice<this.NumSlices; slice++ )
					AffectedStickers.Add( new List<Sticker>() );
			}

			if( Earthquake )
			{
				Vector3D cen = sticker.Poly.Center;
				if( Pants.IsPointInsideOptimized( cen ) )
					AffectedStickers[0].Add( sticker );
				return;
			}

			if( Geodesic )
			{
				// Slices are the strips between consecutive cuts, ordered left to right.
				// NOTE: We don't use the sticker center here. A long thin sticker curving along a hypercycle can have its
				//		 (Euclidean) center outside of it. The sticker lies between two cuts, so the average signed distance
				//		 of its vertices does too.
				// The center is a cheap first check, since most stickers are well away from the strips.
				double d = Axis.SignedDistance( sticker.Poly.Center );
				if( d > GeodesicOffsets.First() + GeodesicMargin || d < GeodesicOffsets.Last() - GeodesicMargin )
					return;
				d = Axis.SignedDistance( sticker.Poly.Vertices );
				for( int slice=0; slice<this.NumSlices; slice++ )
				{
					if( d < GeodesicOffsets[slice] && d > GeodesicOffsets[slice+1] )
					{
						AffectedStickers[slice].Add( sticker );
						return;
					}
				}
				return;
			}

			System.Func<CircleNE, Vector3D, bool> isInside = ( c, t ) => sphericalPuzzle ?
				 CircleNE.IsPointInsideNE( c, t ) : CircleNE.IsPointInsideFast( c, t );

			if( Systolic )
			{
				// Systolic puzzles are special.
				//isInside = ( c, t ) => CircleNE.isPointInsideHypercycle( c, t );

				// Only 1 ribbon supported to start.
				System.Diagnostics.Debug.Assert( Circles.Length == 6 );
				for( int slice=1; slice<=3; slice++ )
				{
					var circles = CirclesForSystolicSlice( slice );
					CircleNE c1 = circles[0];
					CircleNE c2 = circles[1];

					// ZZZ - We could make this even faster because we are repeating this calculation for the same circle pairs.
					//		 We could cache a map from pairs of circles to contained stickers to avoid that.
					//if( !isInside( c1, sticker.Poly.Center ) && isInside( c2, sticker.Poly.Center ) )
					if( CircleNE.isBetweenHypercyclesFast( c1, c2, sticker.Poly.Center ) )
					{
						AffectedStickers[slice-1].Add( sticker );
					}
				}

				return;
			}

			// Slices are ordered by depth.
			// We cycle from the inner slice outward.
			for( int slice=0; slice<this.Circles.Length; slice++ )
			{
				if( isInside( Circles[slice], sticker.Poly.Center ) )
				{
					AffectedStickers[slice].Add( sticker );
					return;
				}
			}

			// If we made it here for spherical puzzles, we are in the last slice.
			// Second check was needed for {3,5} 8C
			if( sphericalPuzzle && 
				( this.NumSlices != this.Circles.Length ) )
				AffectedStickers[this.NumSlices-1].Add( sticker );
		}

		public Mobius MobiusForTwist( PuzzleConfig config, SingleTwist twist, double rotation, bool useSystolicTwistData = false )
		{
			Geometry g = config.Geometry;

			Mobius mobius = new Mobius();
			if( Geodesic )
			{
				// In the annulus picture, a rotation by an angle is a translation by that fraction of the geodesic length.
				// Positive rotations translate forward along the axis (CCW as seen from the left side).
				double dist = rotation / ( 2 * System.Math.PI ) * GeodesicLength;
				mobius = Axis.Translation( dist );
			}
			else if( config.Systolic )
			{
				int hexSeg = useSystolicTwistData ?
					SliceMask.MaskToDirSeg( twist.SliceMaskSystolic ) :
					SliceMask.MaskToDirSeg( twist.SliceMask );
				//System.Diagnostics.Trace.WriteLine( "Slicemask: " + twist.SliceMask + "\tHexseg:" + hexSeg );

				Vector3D p1 = this.Pants.Hexagon.Segments[hexSeg].P2;
				Vector3D p2 = Pants.Hexagon.Segments[hexSeg].P1;
				if( Pants.Isometry.Reflected )
					R3.Core.Utils.SwapPoints( ref p1, ref p2 );
				System.Diagnostics.Debug.Assert( !Reverse );

				// Earthquake puzzles twist twice as far.
				if( !config.Earthquake )
					rotation /= 2;

				mobius.Geodesic( Geometry.Hyperbolic, p1, p2, rotation );
			}
			else
			{
				mobius.Elliptic( g, Center, Reverse ? rotation * -1 : rotation );
			}
			return mobius;
		}
	}
}
