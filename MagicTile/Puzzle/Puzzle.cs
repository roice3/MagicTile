namespace MagicTile
{
	using MagicTile.Utils;
	using R3.Core;
	using R3.Drawing;
	using R3.Geometry;
	using R3.Math;
	using System;
	using System.Collections.Generic;
	using System.Diagnostics;
	using System.Drawing;
	using System.Linq;
	using System.Numerics;
	using System.Threading.Tasks;

	public interface IStatusCallback
	{
		void Status( string message );
		bool Cancelled { get; }
	}

	public class Puzzle
	{
		public Puzzle()
		{
			m_masters = new List<Cell>();
			m_slaves = new Dictionary<Cell, List<Cell>>();
			IRPCells = new Cell[] {};
			m_stateCalcCells = new List<Cell>();
			m_stateCalcCellSet = new HashSet<Cell>();
			AllTwistData = new List<IdentifiedTwistData>();
			Config = new PuzzleConfig();
			TextureHelper = new TextureHelper();
			MacroList = new MacroList();
		}

		/// <summary>
		/// The puzzle configuration for this puzzle.
		/// </summary>
		public PuzzleConfig Config { get; set; }

		/// <summary>
		/// A description of the topology.
		/// </summary>
		public string Topology { get; set; }

		/// <summary>
		/// Access to the master cells for this puzzle.
		/// </summary>
		public List<Cell> MasterCells { get { return m_masters; } }
		private List<Cell> m_masters;

		/// <summary>
		/// The border of the fundamental domain.
		/// </summary>
		public Segment[] MasterBoundary { get; private set; }

		/// <summary>
		/// Access to the slave cells for a master cell.
		/// </summary>
		public IEnumerable<Cell> SlaveCells( Cell master )
		{
			List<Cell> slaves;
			if( !m_slaves.TryGetValue( master, out slaves ) )
				return new Cell[] {};
			return slaves;
		}
		private Dictionary<Cell, List<Cell>> m_slaves;

		/// <summary>
		/// Access to all cells.
		/// </summary>
		public IEnumerable<Cell> AllCells
		{
			get
			{
				foreach( Cell master in this.MasterCells )
				{
					yield return master;
					foreach( Cell slave in this.SlaveCells( master ) )
						yield return slave;
				}
			}
		}

		/// <summary>
		/// Access to all the slave cells in the puzzle.
		/// </summary>
		public IEnumerable<Cell> AllSlaveCells
		{
			get
			{
				foreach( Cell master in this.MasterCells )
				foreach( Cell slave in this.SlaveCells( master ) )
					yield return slave;
			}
		}

		public bool IsStateCalcCell( Cell cell )
		{
			return m_stateCalcCellSet.Contains( cell );
		}

		/// <summary>
		/// Access to the cells needed to render on a rolled up surface.
		/// </summary>
		public Cell[] SurfaceRenderingCells { get; private set; }

		/// <summary>
		/// The cells for an associated IRP, if we have one.
		/// </summary>
		public Cell[] IRPCells { get; private set; }

		/// <summary>
		/// Access to IRP translations.
		/// </summary>
		public IEnumerable<Translation> IRPTranslations
		{
			get
			{
				if( m_translations == null )
					return new Translation[] { };
				return m_translations;
			}
		}
		private Translation[] m_translations;

		/// <summary>
		/// The main list of all twist data.
		/// </summary>
		public List<IdentifiedTwistData> AllTwistData { get; private set; }

		/// <summary>
		/// Access to the puzzle state.
		/// </summary>
		public State State { get; set; }

		/// <summary>
		/// Our twist history.
		/// </summary>
		public TwistHistory TwistHistory { get; set; }

		/// <summary>
		/// Macros for this puzzle.
		/// </summary>
		public MacroList MacroList { get; set; }

		/// <summary>
		/// Whether or not we have surface config.
		/// </summary>
		public bool HasSurfaceConfig
		{
			get
			{
				return
					Config.SurfaceConfig != null &&
					Config.SurfaceConfig.Configured;
			}
		}

		/// <summary>
		/// Whether or not we have an associated skew polyhedron.
		/// </summary>
		public bool HasSkew { get; set; }

		/// <summary>
		/// Whether or not we can only be shown as a skew polyhedron.
		/// </summary>
		public bool OnlySkew { get; set; }

		/// <summary>
		/// Clear out our internal caches.
		/// </summary>
		private void Clear()
		{
			m_masters.Clear();
			m_slaves.Clear();
			this.IRPCells = new Cell[] {};
			m_translations = null;
			m_stateCalcCells.Clear();
			AllTwistData.Clear();
			m_twistDataNearTree.Reset( NearTree.GtoM( this.Config.Geometry ) );
			m_cellNearTree.Reset( NearTree.GtoM( this.Config.Geometry ) );
			this.MacroList.Clear();
			this.Topology = string.Empty;
		}

		private static void StatusOrCancel( IStatusCallback callback, string message )
		{
			if( callback.Cancelled )
				throw new OperationCanceledException( "Puzzle building cancelled." );

			callback.Status( message );
		}

		public Tiling GenTiling( int num )
		{
			TilingConfig tilingConfig = new TilingConfig( this.Config.P, this.Config.Q, num );
			tilingConfig.Shrink = this.Config.TileShrink;
			Tiling tiling = new Tiling();
			tiling.Generate( tilingConfig );
			return tiling;
		}

		/// <summary>
		/// Build the puzzle.
		/// </summary>
		public void Build( IStatusCallback callback )
		{
			this.Clear();

			// Generate a tiling for use with this puzzle.
			StatusOrCancel( callback, "creating underlying tiling..." );
			Tiling tiling = GenTiling( this.Config.NumTiles );
			Tile template = tiling.Tiles.First();

			// This will track all the tiles we've turned into cells.
			Dictionary<Vector3D, Cell> completed = new Dictionary<Vector3D, Cell>();

			StatusOrCancel( callback, "precalculating identification isometries..." );
			PuzzleIdentifications identifications = PrecalcIdentificationIsometries( tiling, template );

			// Add in all of our cells.
			if( callback.Cancelled )
				return;
			callback.Status( "adding in cells..." );
			foreach( Tile t in MasterCandidates( tiling ) )
			{
				// Have we already done this tile?
				if( completed.ContainsKey( t.Center ) )
					continue;

				// Add it (this will add all the slaves too).
				AddMaster( t, tiling, identifications, completed );
			}

			StatusOrCancel( callback, "analyzing topology..." );
			TopologyAnalyzer topology = new TopologyAnalyzer( this, template );
			topology.Analyze();
			this.Topology = topology.ToString();

			StatusOrCancel( callback, "marking cells for state calcs..." );
			TwistData[] templateTwistDataArray = TemplateTwistData( template ).ToArray();
			SetupGeodesicTranslations( tiling, template, templateTwistDataArray );
			MarkCellsForStateCalcs( tiling, completed, templateTwistDataArray, topology );

			// Slice up the template tile.
			StatusOrCancel( callback, "slicing up template tile..." );
			List<Polygon> tStickers = SliceUpTemplate( tiling, template, templateTwistDataArray );

			StatusOrCancel( callback, "adding in stickers..." );
			if( this.Config.Geometry == Geometry.Spherical )
			{
				// ZZZ - this is only here because we're still drawing spherical directly (without textures).
				foreach( Cell cell in completed.Values )
					AddStickersToCell( cell, tStickers );
			}
			else
			{
				foreach( Cell cell in m_stateCalcCells )
					AddStickersToCell( cell, tStickers );
			}

			StatusOrCancel( callback, "setting up texture coordinates..." );
			SetupTextureCoords();

			StatusOrCancel( callback, "preparing twisting..." );
			SetupTwistDataForFullPuzzle( tiling, topology, templateTwistDataArray );
			SetupCellNearTree( completed );

			// Surface data can be expensive to prepare (e.g. Dini's surface for the default Klein Quartic),
			// so we wait until it is actually needed for display. See EnsureSurfaceData.
			ClearSurfaceVars();
			m_surfaceDataState = SurfaceDataState.NotPrepared;
			if( this.HasSurfaceConfig && Config.SurfaceConfig.Surface == Surface.Dini )
				Dini = CalcDiniParams();

			StatusOrCancel( callback, "loading and preparing irp data..." );
			try 
			{ 
				LoadIRP( callback ); 
			}
			catch( System.Exception ex )
			{
 				StatusOrCancel( callback, ex.Message + "\n" + ex.StackTrace );
			}

			StatusOrCancel( callback, "calculating fundamental domain boundary..." );
			CalcBoundary();
			//TraceGraph();

			if (Config.IsToggling)
			{
				StatusOrCancel(callback, "populating neighbors...");
				PopulateNeighbors( tiling, completed );
			}

			this.State = new State( this.MasterCells.Count, tStickers.Count );
			this.TwistHistory = new TwistHistory();

			int count = this.MasterCells.Count;
			foreach( Cell master in this.MasterCells )
				count += this.SlaveCells( master ).Count();

			Debug.Assert( tiling.Tiles.Count() == completed.Count() );
			callback.Status( "Number of colors:" + this.MasterCells.Count );
			callback.Status( "Number of tiles:" + tiling.Tiles.Count() );
			callback.Status( "Number of cells:" + count );
			callback.Status( "Number of stickers per cell:" + tStickers.Count );
		}

		private void CalcBoundary()
		{
			Dictionary<Vector3D, List<Segment>> segments = new Dictionary<Vector3D, List<Segment>>();
			foreach( Cell c in m_masters )
			foreach( Segment s in c.Boundary.Segments )
			{
				List<Segment> segs;
				if( !segments.TryGetValue( s.Midpoint, out segs ) )
					segs = new List<Segment>();
				segs.Add( s );
				segments[s.Midpoint] = segs;
			}

			MasterBoundary = segments.Values.Where( l => l.Count == 1 ).Select( l => l.First() ).ToArray();
		}

		private IEnumerable<Tile> MasterCandidates( Tiling tiling )
		{
			IEnumerable<Tile> masterCandidates = tiling.Tiles;

			// Hack to make the fundamental region look better for some Klein bottle puzzles.
			// (to match Mathologer video).
			if( Config.Geometry == Geometry.Euclidean )
			{
				if( Config.P == 4 && Config.Q == 4 && Config.ExpectedNumColors == 4 )
				{
					masterCandidates = tiling.Tiles.Where( ( t, index ) => index < 3 || index == 5 ).ToArray();
				}

				if( Config.P == 6 && Config.Q == 3 && Config.ExpectedNumColors == 9 )
				{
					masterCandidates = tiling.Tiles.Where( ( t, index ) => index < 8 || index == 15 ).ToArray();
				}
			}
	
			return masterCandidates;
		}

		private CircleNE SetupTemplateSlicingCircle( Tile template, Distance d, Mobius m )
		{
			CircleNE circle = new CircleNE();
			circle.Center = circle.CenterNE = template.Center;

			double radiusInGeometry = d.Dist( this.Config.P, this.Config.Q );
			switch( this.Config.Geometry )
			{
				case Geometry.Spherical:
					circle.Radius = Spherical2D.s2eNorm( radiusInGeometry );
					break;
				case Geometry.Euclidean:
					circle.Radius = radiusInGeometry;
					break;
				case Geometry.Hyperbolic:
					circle.Radius = DonHatch.h2eNorm( radiusInGeometry );
					break;

			}

			circle.Transform( m );
			return circle;
		}

		private CircleNE[] SetupTemplateSlicingCircles( Tile template, Vector3D center, IEnumerable<Distance> distances )
		{
			Mobius m = new Mobius();
			m.Isometry( this.Config.Geometry, 0, center );
			List<CircleNE> slicers = new List<CircleNE>();
			foreach( Distance d in distances )
				slicers.Add( SetupTemplateSlicingCircle( template, d, m ) );
			return slicers.ToArray();
		}

		private IEnumerable<TwistData> TemplateTwistData( Tile template )
		{
			List<TwistData> result = new List<TwistData>();
			if( this.Config.SlicingCircles == null )
				return result;

			SlicingCircles circles = this.Config.SlicingCircles;

			List<Distance> faceCentered = circles.FaceCentered;
			if( circles.FaceTwisting )
			{
				TwistData twistData = new TwistData();
				twistData.TwistType = ElementType.Face;
				twistData.Center = template.Center;
				twistData.Order = this.Config.P;
				twistData.Circles = SetupTemplateSlicingCircles( template, twistData.Center, faceCentered );				
				result.Add( twistData );
			}

			foreach( Segment s in template.Boundary.Segments )
			{
				List<Distance> edgeCentered = circles.EdgeCentered;
				if( circles.EdgeTwisting )
				{
					TwistData twistData = new TwistData();
					twistData.TwistType = ElementType.Edge;
					twistData.Center = s.Midpoint;
					twistData.Order = 2;
					twistData.Circles = SetupTemplateSlicingCircles( template, twistData.Center, edgeCentered );
					result.Add( twistData );
				}

				List<Distance> vertexCentered = circles.VertexCentered;
				if( circles.VertexTwisting )
				{
					TwistData twistData = new TwistData();
					twistData.TwistType = ElementType.Vertex;
					twistData.Center = s.P1;
					twistData.Order = this.Config.Q;
					twistData.Circles = SetupTemplateSlicingCircles( template, twistData.Center, vertexCentered );
					result.Add( twistData );
				}

				// Long way to go to make this general.
				if( this.Config.Systolic )
				{
					TwistData twistData = new TwistData();
					twistData.TwistType = ElementType.Vertex;	// Thought about making a separate 'systole' type here
					twistData.Center = s.P1;
					twistData.Order = 3;		// The only use here is in controlling twist speed.
					twistData.NumSlices = 3;	// We'll use the slices as a way to mark the 3 directions.

					// I think we could use Eucliden geometry for this isometry too.
					Mobius m = new Mobius();
					double angle = Euclidean2D.AngleToCounterClock( new Vector3D( 1, 0 ), s.P1 );
					m.Elliptic( Geometry.Hyperbolic, new Vector3D(), angle );

					twistData.Pants = new Pants();
					twistData.Pants.SetupHexagonForKQ();
					twistData.Pants.Transform( m );

					// The actual twist Mobius may be 1 of 3, depending on the pants edge twisting.
					// and that will get set later.

					var pantsCircles = Pants.SystolesForKQ();
					List<CircleNE> cutCircles = new List<CircleNE>();
					foreach( Distance d in circles.Systolic )
					{
						List<CircleNE> temp = new List<CircleNE>();
						if( !d.Zero )
						{
							foreach( CircleNE pc in pantsCircles )
							{
								Slicer.OffsetHyperbolicGeodesic( pc, d.Dist( this.Config.P, this.Config.Q ), out Circle c1, out Circle c2 );

								// NOTE: Make the circle NE center the pants, since we are using that as a reference for systolic twists.
								// This will be "outside" the circle, but we can account for that where we need to (in finding affected masters/stickers).
								Vector3D refVert = pc.CenterNE;
								temp.Add( new CircleNE( c1, refVert ) );
								temp.Add( new CircleNE( c2, refVert ) );
							}
						}
						else
							temp.AddRange( pantsCircles );

						// Transform the circles.
						cutCircles.AddRange( temp.Select( c => { c.Transform( m ); return c; } ) );
					}
					twistData.Circles = cutCircles.ToArray();

					result.Add( twistData );
				}
			}

			if( this.Config.Geodesic )
			{
				if( this.Config.SlicingCircles.GeodesicFamily == GeodesicFamily.Petrie )
					result.AddRange( TemplateGeodesicTwistData( template ) );
				else
					result.AddRange( TemplateMirrorTwistData( template ) );
			}

			return result;
		}

		/// <summary>
		/// The cut offsets for geodesic puzzles, sorted from left to right.
		/// </summary>
		private double[] GeodesicCutOffsets()
		{
			// The cut offsets, from left to right.
			// Each distance d gives cuts at hyperbolic distance d on both sides of the geodesic.
			// NOTE: This closely matches the older systolic puzzles. Their S-distance was used as a full width, but the offsetting
			//		 treated the half width as a Euclidean displacement in the disk, so the effective hyperbolic offset was 2*atanh(d/2), which is very nearly d.
			List<double> offsets = new List<double>();
			foreach( Distance d in this.Config.SlicingCircles.Geodesics )
			{
				double offset = d.Dist( this.Config.P, this.Config.Q );
				offsets.Add( offset );
				offsets.Add( -offset );
			}
			return offsets.Distinct( new DoubleEqualityComparer() ).OrderByDescending( o => o ).ToArray();

		}

		/// <summary>
		/// Template twist data for mirror-line geodesic puzzles.
		///
		/// Every mirror line of the tiling is made of sides of characteristic triangles (the triangles with angles pi/p, pi/q and pi/2,
		/// with corners at a face center, a vertex and an edge midpoint). Each side lies on exactly one mirror line,
		/// so we make one twist data per side of the template tile's triangles, centered at the side's midpoint.
		/// We include all the kinds of sides that lie on the chosen kind of mirror line (see GeodesicFamily).
		///
		/// A mirror line that cuts through a tile's interior is one of its symmetry axes, so it passes through the face center.
		/// The only other mirror lines touching a tile run along its edges. Both are covered by the tile's own triangles.
		///
		/// The orientations here (away from the face center or vertex) are consistent for all copies of a side.
		/// A canonical orientation for each surface geodesic is chosen when we set up the full puzzle.
		/// </summary>
		private IEnumerable<TwistData> TemplateMirrorTwistData( Tile template )
		{
			List<TwistData> result = new List<TwistData>();
			double[] sorted = GeodesicCutOffsets();
			if( sorted.Length < 2 )
				return result;

			// Which kinds of sides lie on these mirror lines?
			// Sides meeting at a corner with an odd angle (pi/m, m odd) are on the same mirror line.
			HashSet<GeodesicFamily> types = new HashSet<GeodesicFamily>();
			types.Add( this.Config.SlicingCircles.GeodesicFamily );
			for( int i = 0; i < 2; i++ )
			{
				if( this.Config.P % 2 == 1 && ( types.Contains( GeodesicFamily.Q ) || types.Contains( GeodesicFamily.R ) ) )
				{
					types.Add( GeodesicFamily.Q );
					types.Add( GeodesicFamily.R );
				}
				if( this.Config.Q % 2 == 1 && ( types.Contains( GeodesicFamily.P ) || types.Contains( GeodesicFamily.R ) ) )
				{
					types.Add( GeodesicFamily.P );
					types.Add( GeodesicFamily.R );
				}
			}

			List<Segment> segs = template.Boundary.Segments;
			double margin = 2 * segs.Max( seg => DonHatch.e2hNorm( seg.P1.Abs() ) );
			Vector3D origin = new Vector3D();

			// NOTE: The template is centered at the origin, so segment midpoints are hyperbolic midpoints.
			List<TwistData> sides = new List<TwistData>();
			foreach( Segment seg in segs )
			{
				if( types.Contains( GeodesicFamily.Q ) )
				{
					TwistData q = MirrorSide( GeodesicFamily.Q, origin, seg.Midpoint, edgeMid: seg.Midpoint, vertex: seg.P1 );
					q.GeodesicKeyEdgeEnd = seg.P2;
					sides.Add( q );
				}
				if( types.Contains( GeodesicFamily.R ) )
				{
					// The vertex at the start of this segment, between the previous segment and this one.
					Segment prev = segs[( segs.IndexOf( seg ) + segs.Count - 1 ) % segs.Count];
					TwistData r = MirrorSide( GeodesicFamily.R, origin, seg.P1, edgeMid: seg.Midpoint, vertex: seg.P1 );
					r.GeodesicKeyEdgeMid2 = prev.Midpoint;
					sides.Add( r );
				}
				if( types.Contains( GeodesicFamily.P ) )
				{
					sides.Add( MirrorSide( GeodesicFamily.P, seg.P1, seg.Midpoint, edgeMid: seg.Midpoint, vertex: seg.P1 ) );
					sides.Add( MirrorSide( GeodesicFamily.P, seg.P2, seg.Midpoint, edgeMid: seg.Midpoint, vertex: seg.P2 ) );
				}
			}

			double spacing = sides.Max( t => t.GeodesicSideLength );
			foreach( TwistData twistData in sides )
			{
				twistData.GeodesicOffsets = sorted;
				twistData.Circles = sorted.Select( o => (CircleNE)new GeodesicCut( twistData.Axis, o ) ).ToArray();
				twistData.NumSlices = sorted.Length - 1;
				twistData.GeodesicMargin = margin;
				twistData.GeodesicSpacing = spacing;
				result.Add( twistData );
			}

			return result;
		}

		/// <summary>
		/// Twist data for one side of a characteristic triangle, oriented from 'start' to 'end'.
		/// </summary>
		private static TwistData MirrorSide( GeodesicFamily type, Vector3D start, Vector3D end, Vector3D? edgeMid, Vector3D? vertex )
		{
			Mobius toFrame = new Mobius();
			toFrame.Isometry( Geometry.Hyperbolic, 0, -start );
			Mobius fromFrame = toFrame.Inverse();
			Vector3D dir = toFrame.Apply( end );
			double length = DonHatch.e2hNorm( dir.Abs() );
			dir.Normalize();
			Vector3D center = fromFrame.Apply( dir * DonHatch.h2eNorm( length / 2 ) );

			TwistData twistData = new TwistData();
			twistData.TwistType = ElementType.Geodesic;
			twistData.Center = center;
			twistData.Order = 1;	// Set properly once we know how long the closed geodesics are.
			twistData.Axis = new GeodesicAxis( center, end );
			twistData.GeodesicSideType = type;
			twistData.GeodesicSideLength = length;
			twistData.GeodesicKeyEdgeMid = edgeMid;
			twistData.GeodesicKeyVertex = vertex;
			return twistData;
		}

		/// <summary>
		/// For mirror geodesics, find the shortest translation along a geodesic that is a symmetry of the tiling.
		/// (For Petrie geodesics, we already know it.)
		///
		/// Such a translation takes the face centers and vertices on the geodesic to others of the same kind, so we try those distances in order,
		/// and take the first that maps the template tile to a tile (center to a center, and a vertex to a vertex).
		/// Since translations preserve orientation, that is enough to make it a symmetry.
		/// </summary>
		private void SetupGeodesicTranslations( Tiling tiling, Tile template, TwistData[] templateTwistDataArray )
		{
			if( !this.Config.Geodesic || this.Config.SlicingCircles.GeodesicFamily == GeodesicFamily.Petrie )
				return;

			TwistData[] geodesic = templateTwistDataArray.Where( t => t.Geodesic ).ToArray();
			if( geodesic.Length == 0 )
				return;

			// All mirror lines of one kind are equivalent under the symmetry group, so one suffices.
			GeodesicAxis axis = geodesic[0].Axis;

			PointLookup centers = new PointLookup(), vertices = new PointLookup();
			foreach( Tile tile in tiling.Tiles )
			{
				centers.Add( tile.Center );
				foreach( Segment seg in tile.Boundary.Segments )
					vertices.Add( seg.P1 );
			}

			// Positions along the axis of centers and vertices on it.
			List<double> centerPositions = new List<double>(), vertexPositions = new List<double>();
			foreach( Tile tile in tiling.Tiles )
			{
				double? s = axis.AlongPosition( tile.Center );
				if( s.HasValue )
					centerPositions.Add( s.Value );
				foreach( Segment seg in tile.Boundary.Segments )
				{
					s = axis.AlongPosition( seg.P1 );
					if( s.HasValue )
						vertexPositions.Add( s.Value );
				}
			}

			List<double> candidates = new List<double>();
			foreach( List<double> positions in new List<double>[] { centerPositions, vertexPositions } )
			foreach( double s1 in positions )
			foreach( double s2 in positions )
			{
				if( s2 - s1 > 1e-6 )
					candidates.Add( s2 - s1 );
			}

			Vector3D vertex0 = template.Boundary.Segments[0].P1;
			double translation = 0;
			foreach( double t in candidates.Distinct( new DoubleEqualityComparer() ).OrderBy( t => t ) )
			{
				Mobius m = axis.Translation( t );
				if( centers.Contains( m.Apply( template.Center ) ) && vertices.Contains( m.Apply( vertex0 ) ) )
				{
					translation = t;
					break;
				}
			}

			Debug.Assert( translation > 0 );
			foreach( TwistData td in geodesic )
				td.GeodesicTranslation = translation;
		}

		/// <summary>
		/// A set of points in the disk, with lookups to a small Euclidean tolerance.
		/// Points very close to the boundary are ignored.
		/// </summary>
		private class PointLookup
		{
			public const double MaxRadius = 0.999;
			private const double m_cellSize = 1e-4;
			private const double m_tolerance = 1e-6;
			private Dictionary<long, List<Vector3D>> m_buckets = new Dictionary<long, List<Vector3D>>();

			private static long Index( double c ) { return (long)Math.Floor( c / m_cellSize ); }
			private static long Key( long i, long j ) { return i * 1000003 + j; }

			public void Add( Vector3D p )
			{
				if( p.Abs() > MaxRadius )
					return;
				long key = Key( Index( p.X ), Index( p.Y ) );
				List<Vector3D> list;
				if( !m_buckets.TryGetValue( key, out list ) )
				{
					list = new List<Vector3D>();
					m_buckets[key] = list;
				}
				list.Add( p );
			}

			public bool Contains( Vector3D p )
			{
				if( p.Abs() > MaxRadius )
					return false;
				long i0 = Index( p.X ), j0 = Index( p.Y );
				for( long i = i0 - 1; i <= i0 + 1; i++ )
				for( long j = j0 - 1; j <= j0 + 1; j++ )
				{
					List<Vector3D> list;
					if( m_buckets.TryGetValue( Key( i, j ), out list ) && list.Any( v => v.Compare( p, m_tolerance ) ) )
						return true;
				}
				return false;
			}
		}

		/// <summary>
		/// Template twist data for geodesic puzzles.
		/// 
		/// We use the Petrie-midpoint geodesics: these join midpoints of consecutive edges of a Petrie polygon,
		/// so they cut one corner of each face they cross (alternating sides).
		/// Each face corner is cut by exactly one of them, so we make one twist data per corner of the template tile,
		/// centered at the midpoint of the corner-cutting step. The forward point of the axis is the next step's midpoint.
		/// 
		/// The orientations here are provisional. A canonical orientation for each surface geodesic is chosen when we set up the full puzzle.
		/// </summary>
		private IEnumerable<TwistData> TemplateGeodesicTwistData( Tile template )
		{
			List<TwistData> result = new List<TwistData>();

			double[] sorted = GeodesicCutOffsets();
			if( sorted.Length < 2 )
				return result;

			List<Segment> segs = template.Boundary.Segments;
			int p = segs.Count;
			for( int i=0; i<p; i++ )
			{
				// The corner is at the start of segment i.
				// NOTE: The template is centered at the origin, so segment midpoints are hyperbolic midpoints.
				Segment prev = segs[( i + p - 1 ) % p];
				Segment next = segs[i];
				Vector3D ma = prev.Midpoint;
				Vector3D mb = next.Midpoint;

				// Work in a frame where ma is at the origin.
				Mobius toFrame = new Mobius();
				toFrame.Isometry( Geometry.Hyperbolic, 0, -ma );
				Mobius fromFrame = toFrame.Inverse();
				Vector3D dir = toFrame.Apply( mb );
				double step = DonHatch.e2hNorm( dir.Abs() );
				dir.Normalize();
				Vector3D center = fromFrame.Apply( dir * DonHatch.h2eNorm( step / 2 ) );
				Vector3D forward = fromFrame.Apply( dir * DonHatch.h2eNorm( 3 * step / 2 ) );

				TwistData twistData = new TwistData();
				twistData.TwistType = ElementType.Geodesic;
				twistData.Center = center;
				twistData.Order = 1;	// Set properly once we know how long the closed geodesics are.
				twistData.Axis = new GeodesicAxis( center, forward );
				twistData.GeodesicOffsets = sorted;
				twistData.Circles = sorted.Select( o => (CircleNE)new GeodesicCut( twistData.Axis, o ) ).ToArray();
				twistData.NumSlices = sorted.Length - 1;
				twistData.GeodesicMargin = 2 * segs.Max( seg => DonHatch.e2hNorm( seg.P1.Abs() ) );
				twistData.GeodesicSpacing = step;
				twistData.GeodesicSideLength = step;
				twistData.GeodesicTranslation = 2 * step;	// The glide reflection squared.
				twistData.GeodesicEdgeMidBack = ma;
				twistData.GeodesicEdgeMidFront = mb;
				result.Add( twistData );
			}

			return result;
		}

		private class DoubleEqualityComparer : IEqualityComparer<double>
		{
			public bool Equals( double d1, double d2 ) { return Tolerance.Equal( d1, d2 ); }
			public int GetHashCode( double d ) { return Math.Round( d, 6 ).GetHashCode(); }
		}

		/// <summary>
		/// Returns all the circles we want to use to slice up a template cell.
		/// </summary>
		private IEnumerable<CircleNE> Slicers( Tiling tiling, Tile template, IEnumerable<TwistData> templateSlicers )
		{
			HashSet<CircleNE> complete = new HashSet<CircleNE>( new CircleNE_EqualityComparer() );
			List<Tile> templateTile = new List<Tile>();
			templateTile.Add( template );

			if( Config.CoxeterComplex )
			{
				// templateSlicers will be empty, since we don't allow twisting.
				// Fill it out with the slicers we want.
				TwistData td = new TwistData();
				Circle c = new Circle( template.Boundary.Start.Value, template.Boundary.Mid.Value );

				for( int i = 0; i < Config.P; i++ )
				{
					Mobius m = new Mobius();
					m.Elliptic( Geometry.Spherical, new Complex(), Math.PI * i / Config.P );
					CircleNE cNE = new CircleNE( c, template.Boundary.Segments[0].P2 );
					cNE.Transform( m );
					yield return cNE;
				}
			}
			else if( Config.Geodesic )
			{
				foreach( CircleNE cut in GeodesicSlicers( tiling, template, templateSlicers ) )
					yield return cut;
			}
			else
			{ 
				foreach( TwistData twistData in templateSlicers )
				foreach( CircleNE slicingCircle in twistData.Circles )
				{
					List<Isometry> isometries;

					// For spherical puzzles, just use all the tiles. There won't be that many.
					if( Config.Geometry == Geometry.Spherical )
					{
						isometries = tiling.Tiles.Select( t => t.Isometry ).ToList();
					}
					else
					{
						// Use all edge and vertex incident tiles.
						var tiles = templateTile.Concat( template.EdgeIncidences.Concat( template.VertexIndicences ) );
						isometries = tiles.Select( t => t.Isometry ).ToList();
					}

					// We may need to use more tiles for slicing on Euclidean and Hyperbolic puzzles.
					// This code doesn't work for the systolic puzzle though (because the slicing circles cover so many tiles).
					if( (Config.Geometry == Geometry.Euclidean || Config.Geometry == Geometry.Hyperbolic) && !Config.Systolic && !Config.Geodesic )
					{
						// Get all tiles within the slicing circle.
						double cutoff = slicingCircle.Radius;
						var nearCenter = tiling.Tiles.Where(
							t => t.Center.Abs() <= cutoff || 
							t.Boundary.Vertices.Any( v => v.Abs() <= cutoff ) ).ToList();
						foreach( Tile t in nearCenter )
						{
							// Ugh, there is a bug somewhere that makes t.Isometry be mirrored for one of the tiles.
							// This is why I recaculate below vs. using the stored isometry in the tile.
							//isometries.Add( t.Isometry );

							Isometry isometry = new Isometry();
							isometry.CalculateFromTwoPolygons(template, t.Boundary, this.Config.Geometry);
							isometry = isometry.Inverse();
							isometries.Add(isometry);
						}

						// Another hack to avoid a limitation of the slicer (it doesn't support tangent arc slices).
						var d = this.Config.SlicingCircles.FaceCentered;
						if( d != null && d.Count == 1 &&
							d[0].P == 1 && d[0].Q == 1 && d[0].R == 1 )
						{
							slicingCircle.Radius *= 0.999;
						}
					}

					foreach( Isometry i in isometries )
					{
						CircleNE result = slicingCircle.Clone();
						result.Transform( i );

						if( complete.Contains( result ) )
							continue;

						complete.Add( result );
						yield return result;
					}
				}
			}
		}

		/// <summary>
		/// The cuts that slice the template tile for geodesic puzzles.
		/// 
		/// Wide strips can have cuts from geodesics that pass well away from the template, 
		/// so we can't just use the geodesics of nearby tiles, like we do for other puzzles.
		/// A lift of a geodesic whose cut at offset w reaches the template's circumcircle (radius ρ) is within w + ρ of the origin,
		/// and it cuts a corner of some tile within half a step of that, so that tile's center is within w + 2ρ + step/2.
		/// We take the geodesics of all those tiles, and keep the cuts that come within ρ of the origin.
		/// </summary>
		private IEnumerable<CircleNE> GeodesicSlicers( Tiling tiling, Tile template, IEnumerable<TwistData> templateSlicers )
		{
			TwistData[] geodesicTemplates = templateSlicers.Where( t => t.Geodesic ).ToArray();
			if( geodesicTemplates.Length == 0 )
				yield break;

			double maxOffset = geodesicTemplates.Max( t => t.GeodesicOffsets.Max( o => Math.Abs( o ) ) );
			double step = geodesicTemplates.Max( t => t.GeodesicSpacing );
			double circumRadius = template.Boundary.Vertices.Max( v => DonHatch.e2hNorm( v.Abs() ) );
			double cutoff = maxOffset + 2 * circumRadius + step / 2 + 1e-6;

			List<Isometry> isometries = new List<Isometry>();
			isometries.Add( new Isometry() );
			foreach( Tile t in tiling.Tiles )
			{
				if( t.Center.Abs() >= 1 || DonHatch.e2hNorm( t.Center.Abs() ) > cutoff )
					continue;

				// See the note about mirrored tile isometries in Slicers.
				Isometry isometry = new Isometry();
				isometry.CalculateFromTwoPolygons( template, t.Boundary, this.Config.Geometry );
				isometries.Add( isometry.Inverse() );
			}

			// NOTE: The standard comparer also compares CenterNE, which differs for the same cut coming from different lifts.
			HashSet<Circle> complete = new HashSet<Circle>( new CurveComparer() );
			foreach( TwistData twistData in geodesicTemplates )
			foreach( CircleNE slicingCircle in twistData.Circles )
			foreach( Isometry i in isometries )
			{
				GeodesicCut cut = ( (GeodesicCut)slicingCircle ).Clone();
				cut.Transform( i );

				// Does it come near the template?
				if( Math.Abs( cut.SignedDistance( new Vector3D() ) ) > circumRadius + 1e-6 )
					continue;

				if( complete.Contains( cut ) )
					continue;

				complete.Add( cut );
				yield return cut;
			}
		}

		/// <summary>
		/// Compares circles as curves (center and radius, or the line through two points).
		/// </summary>
		private class CurveComparer : IEqualityComparer<Circle>
		{
			public bool Equals( Circle c1, Circle c2 )
			{
				if( c1.IsLine != c2.IsLine )
					return false;
				if( c1.IsLine )
				{
					Vector3D d1 = c1.P2 - c1.P1, d2 = c2.P2 - c2.P1;
					return
						Tolerance.Zero( d1.Cross( d2 ).Abs() ) &&
						Tolerance.Zero( d1.Cross( c2.P1 - c1.P1 ).Abs() );
				}
				return c1.Center == c2.Center && Tolerance.Equal( c1.Radius, c2.Radius );
			}

			public int GetHashCode( Circle c )
			{
				if( c.IsLine )
					return 0;
				return Math.Round( c.Radius, 5 ).GetHashCode();
			}
		}

		// ZZZ - move all this puzzle slicing code to a separate file.
		private List<Polygon> SliceUpTemplate( Tiling tiling, Tile template, TwistData[] templateTwistDataArray )
		{
			List<CircleNE> slicers = Slicers( tiling, template, templateTwistDataArray ).ToList();
			List<Polygon> slicees = new List<Polygon>(), sliced = null;
			slicees.Add( template.Drawn );
			SliceRecursive( slicees, slicers, ref sliced );

			if( this.Config.CoxeterComplex )
			{
				// Order the stickers, so we can change their colors appropriately.
				sliced = sliced.OrderBy( p => Euclidean2D.AngleToCounterClock( p.Center, new Vector3D( 1, 0 ) ) ).ToList();
			}
			
			// ZZZ - Hacky to special case this,
			//		 but I'm not sure how the general solution will go.
			if( this.Config.Earthquake )
			{
				slicers.Clear();
				for( int i=0; i<7; i++ )
				{
					Mobius m = new Mobius();
					m.Elliptic( Geometry.Hyperbolic, new Complex(), Math.PI * 2 * i / 7 );
					CircleNE c = new CircleNE() { P1 = new Vector3D(), P2 = new Vector3D( 1, 0 ), Radius = double.PositiveInfinity, CenterNE = new Vector3D( 0, 0.5 ) };
					c.Transform( m );
					slicers.Add( c );
				}

				List<Polygon> result = new List<Polygon>();
				result.Add( sliced[4] );
				slicees = sliced.Except( result ).ToList();
				List<Polygon> temp = new List<Polygon>();
				SliceRecursive( slicees, slicers, ref temp );
				result.AddRange( temp );
				return result;
			}

			// Some slicing is complicated enough that stickers have zero area.  Remove such stickers.
			sliced = sliced.Where( p => !Tolerance.Zero( p.SignedArea ) ).ToList();

			return sliced;
		}

		private void SliceRecursive( List<Polygon> slicees, List<CircleNE> slicers, ref List<Polygon> sliced )
		{
			// We're done if we've used up all the slicing circles.
			if( 0 == slicers.Count )
			{
				sliced = slicees;
				return;
			}

			// Use the next circle to slice it all up.
			int lastIndex = slicers.Count - 1;
			CircleNE slicer = slicers[lastIndex];
			List<Polygon> tempSliced = new List<Polygon>();
			foreach( Polygon slicee in slicees )
			{
				List<Polygon> tempSliced2;
				if( slicer is GeodesicCut )
				{
					SlicePolygonWithGeodesicCut( slicee, (GeodesicCut)slicer, this.Config.SlicingCircles.Thickness, out tempSliced2 );
				}
				else if( Config.Systolic )
				{
					// ZZZ - cuts may be hypercycles (not geodesic). Hoping it is close enough.
					Slicer.SlicePolygonWithHyperbolicGeodesic( slicee, slicer, this.Config.SlicingCircles.Thickness, out tempSliced2 );
				}
				else
					Slicer.SlicePolygon( slicee, slicer, this.Config.Geometry, this.Config.SlicingCircles.Thickness, out tempSliced2 );
				tempSliced.AddRange( tempSliced2 );
			}

			// On to the next level...
			slicers.RemoveAt( lastIndex );
			SliceRecursive( tempSliced, slicers, ref sliced );
		}

		/// <summary>
		/// Slice a polygon with a thickened geodesic cut.
		/// The cut is the band between the hypercycles at offset +- thickness/2 from it, and is removed.
		/// Because the cut knows its axis, we can tell which side of it each piece is on by signed distance.
		/// (We average over the piece's vertices, since the centroid of a piece curving along a hypercycle can be on the other side of it.)
		/// </summary>
		private static void SlicePolygonWithGeodesicCut( Polygon slicee, GeodesicCut cut, double thickness, out List<Polygon> output )
		{
			output = new List<Polygon>();
			double half = thickness / 2;
			GeodesicAxis axis = cut.Axis;
			Circle left = axis.Hypercycle( cut.Offset + half );
			Circle right = axis.Hypercycle( cut.Offset - half );

			List<Polygon> sliced;
			Slicer.SlicePolygon( slicee.Clone(), left, out sliced );
			foreach( Polygon piece in sliced )
				if( axis.SignedDistance( piece.Vertices ) > cut.Offset + half )
					output.Add( piece );

			Slicer.SlicePolygon( slicee.Clone(), right, out sliced );
			foreach( Polygon piece in sliced )
				if( axis.SignedDistance( piece.Vertices ) < cut.Offset - half )
					output.Add( piece );
		}

		// ZZZ - clean up naming (confusing with classes in PuzzleConfig.cs).
		private class PuzzleIdentification
		{
			public bool UseMirrored { get; set; }	// ZZZ - move to list class below?
			public Isometry Unmirrored { get; set; }
			public Isometry Mirrored { get; set; }

			public IEnumerable<Isometry> Isometries
			{
				get
				{
					List<Isometry> useMe = new List<Isometry>();
					if( UseMirrored )
					{
						useMe.Add( Unmirrored );
						useMe.Add( Mirrored );
					}
					else
					{
						useMe.Add( Unmirrored );
					}
					return useMe;
				}
			}
		}
		private class PuzzleIdentifications : List<PuzzleIdentification> {}

		private PuzzleIdentifications CalcIsometriesFromRelations( Tiling tiling, Tile template )
		{
			PuzzleIdentifications result = new PuzzleIdentifications();

			// Fundamental triangle definition.
			Segment seg = template.Boundary.Segments[0];
			Vector3D
				p1 = new Vector3D(),
				p2 = seg.Midpoint,
				p3 = seg.P1;
			Vector3D[] source = new Vector3D[] { p1, p2, p3 };

			Circle[] mirrors = new Circle[]
			{
				new Circle( p1, p2 ),
				new Circle( p1, p3 ),
				seg.Circle
			};

			Mobius id = Mobius.Identity();
			MobiusEqualityComparer comparer = new MobiusEqualityComparer();

			// Apply the reflections and get the isometries.
			var relations = GroupPresentation.ReadRelations( Config.GroupRelations );
			HashSet<Mobius> relationTransforms = new HashSet<Mobius>( comparer );
			foreach( int[] reflections in relations )
			{
				Vector3D p1r = p1, p2r = p2, p3r = p3;
				foreach( int reflection in reflections )
				{
					ReflectInMirror( mirrors, reflection, ref p1r );
					ReflectInMirror( mirrors, reflection, ref p2r );
					ReflectInMirror( mirrors, reflection, ref p3r );
				}

				Mobius m = new Mobius();
				m.MapPoints( p1r, p2r, p3r, p1, p2, p3 );
				if( !comparer.Equals( m, id ) )
					relationTransforms.Add( m );
			}

			//
			// We need to add in conjugations of the relations as well
			//

			Func<Vector3D, int, int, int, Vector3D> rot = ( v, n, m1, m2 ) =>
			{
				for( int i = 0; i < n; i++ )
				{
					v = mirrors[m1].ReflectPoint( v );
					v = mirrors[m2].ReflectPoint( v );
				}
				return v;
			};

			int max = Config.P * Config.ExpectedNumColors * 2;
			while( relationTransforms.Count < max )
			{
				for( int p = 0; p < Config.P; p++ )
					AddConjugations( relationTransforms, source, v => rot( v, p, 0, 1 ), max );
				/*for( int q = 0; q < Config.Q; q++ )
					AddConjugations( relationTransforms, source, v => rot( v, q, 1, 2 ), max );
				for( int r = 0; r < 2; r++ )
					AddConjugations( relationTransforms, source, v => rot( v, r, 0, 2 ), max );
				for( int i = 0; i < 3; i++ )*/
					AddConjugations( relationTransforms, source, v => mirrors[2].ReflectPoint( v ), max );
			}

			foreach( Mobius m in relationTransforms )
				result.Add( SetupIdent( m ) );

			return result;
		}

		private void AddConjugations( HashSet<Mobius> relationTransforms, Vector3D[] source, Func<Vector3D,Vector3D> transform, int max )
		{
			HashSet<Mobius> conjugations = new HashSet<Mobius>( relationTransforms, new MobiusEqualityComparer() );

			Vector3D
				p1 = source[0],
				p2 = source[1],
				p3 = source[2];

			foreach( Mobius m in relationTransforms )
			{
				Vector3D[] points = new Vector3D[] {
					p1, p2, p3,
					m.Apply( p1 ), m.Apply( p2 ), m.Apply( p3 ) };

				for( int i = 0; i < points.Length; i++ )
					points[i] = transform( points[i] );

				Mobius m2 = new Mobius();
				m2.MapPoints( points[0], points[1], points[2], points[3], points[4], points[5] );
				conjugations.Add( m2 );

				if( conjugations.Count >= max )
					break;
			}

			relationTransforms.UnionWith( conjugations );
		}

		private PuzzleIdentification SetupIdent( Mobius m )
		{
			Isometry isometry = new Isometry( m, null );
			PuzzleIdentification ident = new PuzzleIdentification();
			ident.UseMirrored = false;
			ident.Unmirrored = isometry;
			return ident;
		}

		private void ReflectInMirror( Circle[] mirrors, int index, ref Vector3D point )
		{
			point = mirrors[index].ReflectPoint( point );
		}

		private bool UsingRelations
		{
			get { return !string.IsNullOrEmpty( Config.GroupRelations ); }
		}

		/// <summary>
		/// This is here for puzzle building performance.  We pre-calculate the array of isometries to apply once, 
		/// vs. reflecting everywhere (which is *much* more expensive).
		/// </summary>
		private PuzzleIdentifications PrecalcIdentificationIsometries( Tiling tiling, Tile template )
		{
			if( UsingRelations )
				return CalcIsometriesFromRelations( tiling, template );

			PuzzleIdentifications result = new PuzzleIdentifications();
			IdentificationList identificationList = Config.Identifications;
			if( identificationList == null || identificationList.Count == 0 )
				return result;

			foreach( Identification identification in identificationList )
			{
				List<int> initialEdges = identification.InitialEdges;
				if( initialEdges == null || initialEdges.Count == 0 )
				{
					initialEdges = new List<int>();
					for( int s = 0; s < template.Boundary.Segments.Count; s++ )
						initialEdges.Add( s );
				}

				// We'll have two edge sets, one for identifications, and one for their mirrors.
				// ZZZ - we don't always need to fill out the mirrors.
				List<List<int>> edgeSetList = new List<List<int>>();
				edgeSetList.Add( identification.Edges );
				{
					List<int> mirroredEdgeSet = new List<int>();
					foreach( int edge in identification.Edges )
					{
						int mirroredEdge = this.Config.P - edge;
						mirroredEdgeSet.Add( mirroredEdge );
					}
					edgeSetList.Add( mirroredEdgeSet );
				}

				foreach( int init in initialEdges )
				{
					int initialEdge = init;	// So we can change during mirroring below if necessary.

					// Now cycle through the edge sets.
					PuzzleIdentification ident = new PuzzleIdentification();
					ident.UseMirrored = identification.UseMirroredEdgeSet;
					for( int i=0; i<edgeSetList.Count; i++ )
					{
						List<int> edgeSet = edgeSetList[i];
						bool mirror = i == 1;
						if( mirror && 0 != initialEdge )
							initialEdge = this.Config.P - initialEdge;

						Polygon boundary = template.Boundary.Clone();
						Segment segment = boundary.Segments[initialEdge];

						if( identification.InPlaceReflection )
						{
							Segment reflect = Segment.Line( new Vector3D(), segment.Midpoint );
							boundary.Reflect( reflect );
						}

						boundary.Reflect( segment );

						// Do all the configured reflections.
						int sIndex = initialEdge;
						bool even = boundary.Orientation;
						foreach( int offsetIndex in edgeSet )
						{
							if( even )
								sIndex += offsetIndex;
							else
								sIndex -= offsetIndex;
							even = !even;

							if( sIndex < 0 )
								sIndex += boundary.Segments.Count;
							if( sIndex >= boundary.Segments.Count )
								sIndex -= boundary.Segments.Count;

							boundary.Reflect( boundary.Segments[sIndex] );
						}

						if( identification.EndRotation != 0 )
						{
							double angle = identification.EndRotation * 2 * System.Math.PI / this.Config.P;
							if( mirror )
								angle *= -1;
							Mobius rotate = new Mobius();
							if( IsSpherical && Infinity.IsInfinite( boundary.Center ) )	// Was required for hemi-puzzles.
								rotate.Elliptic( this.Config.Geometry, new Vector3D(), -angle );
							else
								rotate.Elliptic( this.Config.Geometry, boundary.Center, angle );
							boundary.Transform( rotate );
						}

						Isometry isometry = new Isometry();
						isometry.CalculateFromTwoPolygons( template, boundary, this.Config.Geometry );
						isometry = isometry.Inverse();

						if( mirror )
							ident.Mirrored = isometry;
						else
							ident.Unmirrored = isometry;
					}

					result.Add( ident );
				}
			}

			return result;
		}

		/// <summary>
		/// Populate Neighbors of master cells. A neighbor shares a common edge with a cell. By definition, a cell is its own neighbor
		/// </summary>
		private void PopulateNeighbors( Tiling tiling, Dictionary<Vector3D, Cell> completed )
		{
			foreach( Cell master in m_masters )
			{
				master.Neighbors.Add( master );
				Tile masterTile = tiling.TilePositions[master.Center];
				foreach( Tile neighborTile in masterTile.EdgeIncidences )
				{
					Cell neighbor = completed[neighborTile.Center];

					// This can happen for cells near the boundary of our recursion.
					if( neighbor.IndexOfMaster < 0 )
						continue;

					master.Neighbors.Add( neighbor.MasterOrSelf );
					neighbor.MasterOrSelf.Neighbors.Add( master );
				}
			}
		}

		private void AddMaster( Tile tile, Tiling tiling, PuzzleIdentifications identifications, Dictionary<Vector3D, Cell> completed )
		{
			Cell master = SetupCell( tiling.Tiles.First(), tile.Boundary, completed );
			master.IndexOfMaster = m_masters.Count;

			// Paranoia.
			if( 0 != this.Config.ExpectedNumColors &&
				master.IndexOfMaster >= this.Config.ExpectedNumColors )
			{
				//Debug.Assert( false );
				// It will already have an invalid index.
				master.IndexOfMaster = -1;
				return;
			}

			m_masters.Add( master );

			// This is to help with recentering on puzzles constructed via group relations.
			// We need to recurse deeper for some of them, but just for the slaves of the central tile.
			Tile template = tiling.Tiles.First();
			TilingPositions positions = null;
			if( master.IndexOfMaster == 0 && UsingRelations )
			{
				tiling = null;
				positions = new TilingPositions();
				positions.Build( new TilingConfig( Config.P, Config.Q, maxTiles: Config.NumTiles * 5 ) );
			}

			// Now add all the slaves for this master.
			List<Cell> parents = new List<Cell>();
			parents.Add( master );
			AddSlavesRecursive( master, parents, tiling, positions, template, identifications, completed );
		}

		private void AddSlavesRecursive( Cell master, List<Cell> parents, Tiling tiling, TilingPositions positions, Tile template,
			PuzzleIdentifications identifications, Dictionary<Vector3D, Cell> completed )
		{
			// Are we done?
			if( parents.Count == 0 || identifications.Count == 0 )
				return;

			// To track the cells we add at this level.
			List<Cell> added = new List<Cell>();

			foreach( Cell parent in parents )
			foreach( PuzzleIdentification identification in identifications )
			foreach( Isometry identIsometry in identification.Isometries )
			{
				Cell slave = ApplyOneIsometry( master, parent, identIsometry, tiling, positions, template, completed );
				if( slave != null )
					added.Add( slave );
			};

			AddSlavesRecursive( master, added, tiling, positions, template, identifications, completed );
		}

		private Cell ApplyOneIsometry( Cell master, Cell parent, Isometry identIsometry, Tiling tiling, TilingPositions positions, Tile template,
			Dictionary<Vector3D, Cell> completed )
		{
			// Conjugate to get the identification relative to this parent.
			// NOTE: When we don't conjugate, some cells near the boundary are missed being identified.
			//		 I got around that by configuring the number of colors in the puzzle, and never adding more than that expected amount.
			//		 That was maybe a good thing to do anyway.
			// But conjugating was causing me lots of headaches because, e.g. it was causing extraneous mirroring/rotations
			// in puzzles like the Klein bottle, which don't have symmetrical identifications.  So I took it out for now.
			// NOTE: Later I tried conjugating for spherical puzzles, but that just produced bad puzzles (copies would have different colors adjacent).
			//		 So I think this is right.
			//Isometry conjugated = parent.Isometry.Inverse() * identIsometry * parent.Isometry;
			Isometry conjugated = identIsometry;

			// We can use the conjugates when using relations, because those are regular maps.
			//if( UsingRelations )
			//	conjugated = parent.Isometry.Inverse() * identIsometry * parent.Isometry;

			Vector3D newCenter = parent.VertexCircle.CenterNE;
			newCenter = conjugated.ApplyInfiniteSafe( newCenter );

			// ZZZ - Hack for spherical.  Some centers were projecting to very large values rather than DNE.
			if( Infinity.IsInfinite( newCenter ) )
				newCenter = Infinity.InfinityVector2D;

			// In the tiling?
			Tile tile;
			if( tiling != null && !tiling.TilePositions.TryGetValue( newCenter, out tile ) )
			{
				return null;
			}
			if( positions != null && !positions.Positions.Contains( newCenter ) )
			{
				return null;
			}

			// Already done this one?
			if( completed.ContainsKey( newCenter ) )
				return null;

			// New! Add it.
			Polygon boundary = parent.Boundary.Clone();
			boundary.Transform( conjugated );
			Cell slave = SetupCell( template, boundary, completed );
			AddSlave( master, slave );
			return slave;
		}

		private void AddSlave( Cell master, Cell slave )
		{
			// Go ahead and set this.
			slave.Master = master;
			slave.IndexOfMaster = master.IndexOfMaster;

			List<Cell> slaves;
			if( !m_slaves.TryGetValue( master, out slaves ) )
			{
				slaves = new List<Cell>();
				m_slaves[master] = slaves;
			}

			slaves.Add( slave );
		}

		/// <summary>
		/// Does initial creation/setup of a cell.
		/// This will also mark this tile as completed.
		/// NOTE: The passed in boundary should be based on applied identifications (not based on a Tile in the tiling)!
		/// </summary>
		private Cell SetupCell( Tile home, Polygon boundary, Dictionary<Vector3D, Cell> completed )
		{
			Cell cell = new Cell( boundary, boundary.CircumCircle );
			
			// This has to be recalculated, because it may not be the same as the tiling isometries.
			//cell.Isometry = t.Isometry;
			cell.Isometry.CalculateFromTwoPolygons( home, boundary, this.Config.Geometry );

			completed[boundary.Center] = cell;
			return cell;
		}

		/// <summary>
		/// Adds all the stickers to a cell based on template cell stickers.
		/// NOTE: As a memory optimization, we only want to do this for cells 
		///		  involved in state calcs.
		/// </summary>
		private void AddStickersToCell( Cell cell, List<Polygon> tStickers )
		{
			Isometry inv = cell.IsometryInverse;
			for( int i=0; i<tStickers.Count; i++ )
			{
				Polygon transformed = tStickers[i].Clone();
				transformed.Transform( inv );
				Sticker sticker = new Sticker( cell.IndexOfMaster, i, transformed );
				cell.Stickers.Add( sticker );
			}
		}

		/// <summary>
		/// This will calculate texture coordinates and vertices for all our cells.
		/// </summary>
		private void SetupTextureCoords()
		{
			Cell firstMaster = MasterCells.First();
			Vector3D[] templateTextureCoords = TextureHelper.TextureCoords( firstMaster.Boundary, this.Config.Geometry );

			for( int i = 0; i < MasterCells.Count; i++ )
			{
				Cell master = MasterCells[i];
				Vector3D[] masterTextureCoords = Isometry.TransformVertices( templateTextureCoords, master.IsometryInverse );

				// Actually pre-calculate final values? That would require some knowledge from PuzzleRenderer class though,
				// i.e. the scaled "factor" of the texture.
				master.TextureCoords = masterTextureCoords;	
				master.TextureVertices = masterTextureCoords;

				foreach( Cell slave in SlaveCells( master ) )
				{
					// NOTE: We don't set the slave TextureCoords, since we can just use the ones in the master directly.
					slave.TextureVertices = Isometry.TransformVertices( templateTextureCoords, slave.IsometryInverse );
				}
			}

			TextureHelper.SetupElementIndices( firstMaster.Boundary );
		}

		/// <summary>
		/// A texture helper for this puzzle.
		/// </summary>
		internal TextureHelper TextureHelper { get; set; }


		private Isometry IsometryFromOriginToCell( Tiling tiling, TopologyAnalyzer topology, Cell cell, Vector3D templateTwistDataCenter )
		{
			Isometry isometry;
			if( this.Config.Systolic )
			{
				// The isometry needs to keep the underlying hexagon of the pants oriented correctly (and not reversed).
				// In short, this needs to be a Mobius taking the twist data center to the template twist data center, but ALSO needs to be done consistently when from separate parts of the tiling.
				// The latter means we need to get all 3 cells sharing the twist center (a tile vertex), and always map them in the same order (a logical order by master id).
				// This is so ugly, and I'll never understand it again if I have to revisit in the future.

				// Get the 3 cells surrounding the TD center.
				Vector3D vertexAtCell = cell.IsometryInverse.Apply( templateTwistDataCenter );
				List<Tile> incidentTiles = tiling.VertexIncidences[vertexAtCell];
				if( incidentTiles == null || incidentTiles.Count != 3 )
				{
					return null;
				}

				// Order them consisently using our topology analyzer.
				// We'll do this by always starting with the one having the lowest master index.
				int lowestMaster = int.MaxValue;
				int indexWithLowestMaster = 0;
				for( int i=0; i<3; i++ )
				{
					int idx = topology.GetLogicalElementIndex( ElementType.Face, incidentTiles[i].Center );
					if( -1 == idx )
					{
						return null;
					}

					if( idx < lowestMaster )
					{
						lowestMaster = idx;
						indexWithLowestMaster = i;
					}
				}
				
				Vector3D e1 = incidentTiles[indexWithLowestMaster].Center;
				Vector3D e2 = incidentTiles[(indexWithLowestMaster + 1)%3].Center;
				Vector3D e3 = incidentTiles[(indexWithLowestMaster + 2)%3].Center;

				// We may need to swap the latter two to have CCW order.
				Vector3D d1 = e1 - vertexAtCell;
				Vector3D d2 = e2 - vertexAtCell;
				Vector3D d3 = e3 - vertexAtCell;
				if( Euclidean2D.AngleToCounterClock( d1, d2 ) > Euclidean2D.AngleToCounterClock( d1, d3 ) )
					R3.Core.Utils.SwapPoints( ref e2, ref e3 );

				// Map the 3 centers defining the original pants to these points, in CCW order.
				// ZZZ - hardcoding the original centers here will need to be removed if we ever make this general.
				Vector3D s1 = this.MasterCells[0].Center;
				Vector3D s2 = this.MasterCells[7].Center;
				Vector3D s3 = this.MasterCells[1].Center;
				double amountTemplateRotated = Euclidean2D.AngleToCounterClock( new Vector3D( 1, 0 ), templateTwistDataCenter );
				s1.RotateXY( amountTemplateRotated );
				s2.RotateXY( amountTemplateRotated );
				s3.RotateXY( amountTemplateRotated );


				Mobius m = new Mobius();
				m.MapPoints( s1, s2, s3, e1, e2, e3 );
				isometry = new Isometry( m, null );

				///////////// Below is earlier effort before I realized the extra orientation need.
				/*

				// We can do this with a Mobius taking the center of the cell to the center of the master, followed by the correct rotation to get the twist data center to the appropriate vertex.
				// All this rigamarole is needed since some of the cells have reflected isometries.

				Mobius toOrigin = new Mobius();
				toOrigin.Geodesic( Geometry.Hyperbolic, cell.Center, new Vector3D() );


				Vector3D vertexAtCell = cell.IsometryInverse.Apply( templateTwistDataCenter );

				Vector3D tdcAfterMovingToOrigin = toOrigin.Apply( vertexAtCell );
				double angle = Euclidean2D.AngleToCounterClock( tdcAfterMovingToOrigin, templateTwistDataCenter );
				//if( angle > Math.PI )
				//	angle -= 2 * Math.PI;

				Mobius m2 = new Mobius();
				m2.Elliptic( Geometry.Hyperbolic, new Complex(), angle );

				Isometry cellIsometry = new Isometry( m2 * toOrigin, null );
				isometry = cellIsometry.Inverse();

				/////////////////////////////////////
				// Testing checks

				Vector3D testc = cell.Isometry.Apply( cell.Center );
				if( testc.Abs() > .0001 )
				{
					Debug.Assert( false );
				}

				Vector3D mappedCenter = isometry.Apply( templateTwistDataCenter );
				if( vertexAtCell != mappedCenter )
				{
					Debug.Assert( false );
				}

				//////////////////////////////////////
				*/
			}
			else
			{
				isometry = cell.IsometryInverse;
			}
			return isometry;
		}

		private bool TwistDataMapped( Dictionary<Vector3D, TwistData> twistDataMap, Cell cell, Vector3D twistDataCenter, out Vector3D centerSafe )
		{
			// NOTE: This is technically not correct for systolic puzzles, but we only need the CENTER mapped correctly for this check,
			//		 and this isometry will do it more quickly.
			Isometry isometry = cell.IsometryInverse;
			Vector3D mappedCenter = isometry.Apply( twistDataCenter );
			centerSafe = InfinitySafe( mappedCenter );
			return twistDataMap.ContainsKey( centerSafe );
		}

		private TwistData TransformedTwistDataForCell( Tiling tiling, TopologyAnalyzer topology, Cell cell, TwistData untransformed, bool reverse )
		{
			Isometry isometry = IsometryFromOriginToCell( tiling, topology, cell, untransformed.Center );
			if( isometry == null )
				return null;
			return TransformedTwistDataForIsometry( isometry, untransformed, reverse );
		}

		private static TwistData TransformedTwistDataForIsometry( Isometry isometry, TwistData untransformed, bool reverse )
		{
			Vector3D newCenter = isometry.Apply( untransformed.Center );

			TwistData transformedTwistData = new TwistData();
			transformedTwistData.TwistType = untransformed.TwistType;
			transformedTwistData.Center = newCenter;	// NOTE: Can't use InfinitySafe method here! We need this center to stay accurate, for future transformations.
			transformedTwistData.Order = untransformed.Order;
			transformedTwistData.Reverse = reverse;
			transformedTwistData.NumSlices = untransformed.NumSlices;

			// Pants, if they exist.
			if( untransformed.Pants != null )
			{
				transformedTwistData.Pants = untransformed.Pants.Clone();
				transformedTwistData.Pants.Transform( isometry );
			}

			// Our twisting circles.
			List<CircleNE> transformedCircles = new List<CircleNE>();
			foreach( CircleNE circleNE in untransformed.Circles )
			{
				CircleNE copy = circleNE.Clone();
				copy.Transform( isometry );
				transformedCircles.Add( copy );
			}
			transformedTwistData.Circles = transformedCircles.ToArray();

			// Geodesic data.
			if( untransformed.Geodesic )
			{
				transformedTwistData.Axis = untransformed.Axis.Transformed( isometry );
				transformedTwistData.GeodesicOffsets = untransformed.GeodesicOffsets;
				transformedTwistData.GeodesicLength = untransformed.GeodesicLength;
				transformedTwistData.GeodesicMargin = untransformed.GeodesicMargin;
				transformedTwistData.GeodesicSpacing = untransformed.GeodesicSpacing;
				transformedTwistData.GeodesicTranslation = untransformed.GeodesicTranslation;
				transformedTwistData.GeodesicSideType = untransformed.GeodesicSideType;
				transformedTwistData.GeodesicSideLength = untransformed.GeodesicSideLength;
				if( untransformed.GeodesicKeyEdgeMid.HasValue )
					transformedTwistData.GeodesicKeyEdgeMid = isometry.Apply( untransformed.GeodesicKeyEdgeMid.Value );
				if( untransformed.GeodesicKeyVertex.HasValue )
					transformedTwistData.GeodesicKeyVertex = isometry.Apply( untransformed.GeodesicKeyVertex.Value );
				if( untransformed.GeodesicKeyEdgeMid2.HasValue )
					transformedTwistData.GeodesicKeyEdgeMid2 = isometry.Apply( untransformed.GeodesicKeyEdgeMid2.Value );
				if( untransformed.GeodesicKeyEdgeEnd.HasValue )
					transformedTwistData.GeodesicKeyEdgeEnd = isometry.Apply( untransformed.GeodesicKeyEdgeEnd.Value );
				transformedTwistData.GeodesicEdgeMidBack = isometry.Apply( untransformed.GeodesicEdgeMidBack );
				transformedTwistData.GeodesicEdgeMidFront = isometry.Apply( untransformed.GeodesicEdgeMidFront );

				// A reflection keeps the direction of the axis, but swaps its sides.
				if( isometry.Reflected )
				{
					transformedTwistData.GeodesicOffsets = untransformed.GeodesicOffsets.Reverse().Select( o => -o ).ToArray();
					transformedTwistData.Circles = transformedTwistData.Circles.Reverse().ToArray();
				}
			}

			return transformedTwistData;
		}

		/// <summary>
		/// A version dependent helper. This is the current, good way to setup twist data.
		/// </summary>
		private void SetupTwistDataForCell_VersionCurrent( Tiling tiling, TopologyAnalyzer topology, Cell cell, TwistData templateTwistData, bool reverse,
			Dictionary<Vector3D, TwistData> twistDataMap, List<IdentifiedTwistData> collections )
		{
			// Already done this one?
			if( TwistDataMapped( twistDataMap, cell, templateTwistData.Center, out Vector3D centerSafe ) )
				return;

			// A later optimization was to not do all this work until after we check if we are mapped.
			TwistData transformedTwistData = TransformedTwistDataForCell( tiling, topology, cell, templateTwistData, reverse );
			
			// This can happen near the edges for systolic puzzles.
			if( transformedTwistData == null )
				return;

			int index = topology.GetLogicalElementIndex( templateTwistData.TwistType, centerSafe );
			if( -1 == index )
			{
				Debug.Assert( false );
				return;
			}

			IdentifiedTwistData collection = collections[index];
			collection.TwistDataForDrawing.Add( transformedTwistData );
			if( m_stateCalcCells.Contains( cell ) )
				collection.TwistDataForStateCalcs.Add( transformedTwistData );

			transformedTwistData.IdentifiedTwistData = collection;
			twistDataMap[centerSafe] = transformedTwistData;		
		}

		/// <summary>
		/// A version dependent helper.  This is the current, good way to setup twist data.
		/// </summary>
		private void SetupTwistDataForFullPuzzle_VersionCurrent( Tiling tiling, TopologyAnalyzer topology, 
			TwistData[] templateTwistDataArray, Dictionary<Vector3D, TwistData> twistDataMap  )
		{
			// Create collections.
			// We'll create them for all elements, then remove unused ones at the end.
			List<IdentifiedTwistData> collections = new List<IdentifiedTwistData>();
			int count = topology.F + topology.E + topology.V;
			for( int i=0; i<count; i++ )
				collections.Add( new IdentifiedTwistData() );

			//foreach( Cell master in this.MasterCells.Take( 1 ) )
			foreach( Cell master in this.MasterCells )
			foreach( TwistData twistData in templateTwistDataArray )
			{
				bool reverse = false;
				SetupTwistDataForCell_VersionCurrent( tiling, topology, master, twistData, reverse, twistDataMap, collections );
				foreach( Cell slave in SlaveCells( master ) )
				{
					// Avoid a weird issue at the edges.
					// ZZZ - I hope this can go away?
					/*if( this.Config.Systolic && !this.Config.Earthquake )
					{
						if( slave.Center.Abs() > .9 )
							continue;
					}*/

					reverse = master.Reflected ^ slave.Reflected;
					SetupTwistDataForCell_VersionCurrent( tiling, topology, slave, twistData, reverse, twistDataMap, collections );
				}
			}

			// Remove empty ones, assign indices, and save to puzzle.
			collections = collections.Where( i => i.TwistDataForDrawing.Count > 0 ).ToList();
			for( int i=0; i<collections.Count; i++ )
			{
				collections[i].Index = i;
				this.AllTwistData.Add( collections[i] );
			}
		}

		/// <summary>
		/// Sets up twisting for geodesic puzzles.
		///
		/// Every cell gets twist data for each of its corners (via the template), so every lift of every surface geodesic is covered.
		/// We group the corners into surface geodesics by walking forward along the axes (each step takes us to the next corner cut by the same geodesic),
		/// and pick a canonical orientation for each surface geodesic along the way. That orientation is what lets us store a twist without reference to
		/// the side of the geodesic the user clicked on.
		/// </summary>
		private void SetupTwistDataForFullPuzzle_Geodesic( TopologyAnalyzer topology, TwistData[] templateTwistDataArray, Dictionary<Vector3D, TwistData> twistDataMap )
		{
			// For Petrie geodesics, each twist data is at a face corner (cut by the geodesic).
			// For mirror geodesics, each is on a side of a characteristic triangle.
			// We call both "corners" below, and identify them logically.
			bool petrie = this.Config.SlicingCircles.GeodesicFamily == GeodesicFamily.Petrie;
			Dictionary<System.Tuple<int, int, int, int>, int> cornerIds = new Dictionary<System.Tuple<int, int, int, int>, int>();
			List<double> cornerLengths = new List<double>();
			List<TwistData> all = new List<TwistData>();
			HashSet<TwistData> forStateCalcs = new HashSet<TwistData>();

			foreach( Cell master in this.MasterCells )
			foreach( Cell cell in new Cell[] { master }.Concat( SlaveCells( master ) ) )
			{
				if( master.Reflected ^ cell.Reflected )
				{
					// This would require a non-orientable surface, which we don't support for geodesic twisting (yet).
					Debug.Assert( false );
					continue;
				}

				foreach( TwistData template in templateTwistDataArray )
				{
					if( !template.Geodesic )
						continue;

					Vector3D centerSafe;
					if( TwistDataMapped( twistDataMap, cell, template.Center, out centerSafe ) )
						continue;

					TwistData td = TransformedTwistDataForIsometry( cell.IsometryInverse, template, reverse: false );
					bool ok = petrie ?
						SetupGeodesicCorner( td, cell, topology, cornerIds ) :
						SetupMirrorSide( td, cell, topology, cornerIds );
					if( !ok )
						continue;
					while( cornerLengths.Count < cornerIds.Count )
						cornerLengths.Add( petrie ? td.Axis.Step : td.GeodesicSideLength );

					twistDataMap[centerSafe] = td;
					all.Add( td );
					if( m_stateCalcCellSet.Contains( cell ) )
						forStateCalcs.Add( td );
				}
			}

			// Group the corners into surface geodesics, tracking relative orientation.
			// orientation[c] says whether corner c is reversed relative to the root of its set.
			int numCorners = cornerIds.Count;
			int[] parent = Enumerable.Range( 0, numCorners ).ToArray();
			bool[] orientation = new bool[numCorners];
			System.Func<int, int> find = null;
			find = c =>
			{
				if( parent[c] == c )
					return c;
				int root = find( parent[c] );
				orientation[c] ^= orientation[parent[c]];
				parent[c] = root;
				return root;
			};

			// For looking up twist data by center.
			// NOTE: This used to be a hyperbolic NearTree, but that was the slowest part of setting up twisting.
			GeodesicCenterLookup centers = new GeodesicCenterLookup( all );

			// The lengths of the different kinds of triangle sides that make up mirror geodesics.
			double[] sideLengths = templateTwistDataArray.Where( t => t.Geodesic ).Select( t => t.GeodesicSideLength ).Distinct( new DoubleEqualityComparer() ).ToArray();

			// Link each corner to its neighbors along the geodesic, in both directions.
			// (We need both, since neighboring corners might each be oriented toward the other.)
			bool consistent = true;
			foreach( TwistData td in all )
			foreach( Vector3D neighborCenter in GeodesicNeighborCenters( td, petrie, sideLengths ) )
			{
				TwistData neighbor = FindGeodesicTwistData( centers, neighborCenter );
				if( neighbor == null || !neighbor.Axis.SameGeodesic( td.Axis ) )
					continue;

				bool flipped = !td.Axis.SameOrientation( neighbor.Axis );
				int c1 = td.GeodesicCornerId, c2 = neighbor.GeodesicCornerId;
				int r1 = find( c1 ), r2 = find( c2 );
				if( r1 == r2 )
				{
					if( ( orientation[c1] ^ orientation[c2] ) != flipped )
						consistent = false;
					continue;
				}

				parent[r2] = r1;
				orientation[r2] = orientation[c1] ^ orientation[c2] ^ flipped;
			}

			if( !consistent )
			{
				// The geodesics would be one-sided, which we don't support.
				Debug.Assert( false );
				return;
			}

			// Make a collection for each surface geodesic, in a stable order.
			Dictionary<int, IdentifiedTwistData> collections = new Dictionary<int, IdentifiedTwistData>();
			Dictionary<int, int> cornersPerGeodesic = new Dictionary<int, int>();
			Dictionary<int, double> lengthPerGeodesic = new Dictionary<int, double>();
			for( int c = 0; c < numCorners; c++ )
			{
				int root = find( c );
				if( !collections.ContainsKey( root ) )
				{
					collections[root] = new IdentifiedTwistData();
					cornersPerGeodesic[root] = 0;
					lengthPerGeodesic[root] = 0;
				}
				cornersPerGeodesic[root]++;
				lengthPerGeodesic[root] += cornerLengths[c];
			}

			double translation = templateTwistDataArray.First( t => t.Geodesic ).GeodesicTranslation;
			if( translation <= 0 )
			{
				// We couldn't find a translation symmetry along the geodesics (within the tiling we generated).
				Debug.Assert( false );
				return;
			}
			foreach( TwistData td in all )
			{
				int c = td.GeodesicCornerId;
				int root = find( c );
				if( orientation[c] )
					td.FlipGeodesic();

				// The twist is the shortest translation along the geodesic that is a symmetry of the tiling.
				// For Petrie geodesics, that is the glide-reflection squared (a translation by two steps),
				// so if the closed geodesic has r steps, that is an order r/2 twist.
				double length = lengthPerGeodesic[root];
				int order = (int)System.Math.Round( length / translation );
				Debug.Assert( Tolerance.Equal( order * translation, length, 1e-6 ) );
				Debug.Assert( !petrie || cornersPerGeodesic[root] == 2 * order );
				td.Order = System.Math.Max( 1, order );
				td.GeodesicLength = length;
				td.Reverse = false;

				IdentifiedTwistData collection = collections[root];
				td.IdentifiedTwistData = collection;
				collection.TwistDataForDrawing.Add( td );
				if( forStateCalcs.Contains( td ) )
					collection.TwistDataForStateCalcs.Add( td );
			}

			// Twist data on the same lift of a geodesic would do identical work in state calcs, so only keep one per lift.
			foreach( IdentifiedTwistData collection in collections.Values )
			{
				List<TwistData> unique = new List<TwistData>();
				foreach( TwistData td in collection.TwistDataForStateCalcs )
				{
					TwistData match = unique.FirstOrDefault( u => u.Axis.SameGeodesic( td.Axis ) );
					if( match == null )
					{
						unique.Add( td );
						continue;
					}
					Debug.Assert( match.Axis.SameOrientation( td.Axis ) );
				}
				collection.TwistDataForStateCalcs = unique;
			}

			// Assign indices, and save to puzzle.
			foreach( IdentifiedTwistData collection in collections.Values.Where( c => c.TwistDataForDrawing.Count > 0 ) )
			{
				collection.Index = this.AllTwistData.Count;
				this.AllTwistData.Add( collection );
			}
		}

		/// <summary>
		/// The centers where we might find the neighbors of some geodesic twist data, along its geodesic (in both directions).
		/// </summary>
		private static IEnumerable<Vector3D> GeodesicNeighborCenters( TwistData td, bool petrie, double[] sideLengths )
		{
			if( petrie )
			{
				yield return td.Axis.Forward;
				yield return td.Axis.PointAt( -td.Axis.Step, 0 );
				yield break;
			}

			// Mirror geodesics are made of triangle sides, possibly of different kinds (and lengths).
			foreach( double length in sideLengths )
			{
				double dist = ( td.GeodesicSideLength + length ) / 2;
				yield return td.Axis.PointAt( dist, 0 );
				yield return td.Axis.PointAt( -dist, 0 );
			}
		}

		/// <summary>
		/// Fill out which logical triangle side some mirror geodesic twist data is on.
		/// 
		/// We identify sides by the logical elements they touch, using the topology analyzer:
		/// a face-to-edge side by its face, edge, and the edge's two vertices; a face-to-vertex side by its face, vertex, and the vertex's two edges in the face;
		/// a half-edge by its edge and vertex. The extra elements distinguish sides when a face meets the same edge or vertex more than once.
		/// 
		/// The template orientation (away from the vertex or face center) is already consistent for all copies, so no normalization is needed.
		/// Returns false if we couldn't figure this out.
		/// </summary>
		private bool SetupMirrorSide( TwistData td, Cell cell, TopologyAnalyzer topology, Dictionary<System.Tuple<int, int, int, int>, int> cornerIds )
		{
			List<Segment> segs = cell.Boundary.Segments;
			System.Func<Vector3D, int> vertexIndex = v =>
			{
				// The topology analyzer identifies vertices by the cell's own boundary points.
				Segment seg = segs.FirstOrDefault( s => s.P1.Compare( v, 1e-6 ) );
				return seg == null ? -1 : topology.GetLogicalElementIndex( ElementType.Vertex, InfinitySafe( seg.P1 ) );
			};

			// NOTE: The topology analyzer identifies edges by transformed template midpoints, which is exactly how we got these.
			System.Func<Vector3D, int> edgeIndex = mid => topology.GetLogicalElementIndex( ElementType.Edge, InfinitySafe( mid ) );

			int type = (int)td.GeodesicSideType;
			System.Tuple<int, int, int, int> key = null;
			switch( td.GeodesicSideType )
			{
				case GeodesicFamily.Q:
				{
					int face = topology.GetLogicalElementIndex( ElementType.Face, InfinitySafe( cell.Center ) );
					int edge = edgeIndex( td.GeodesicKeyEdgeMid.Value );
					int v1 = vertexIndex( td.GeodesicKeyVertex.Value ), v2 = vertexIndex( td.GeodesicKeyEdgeEnd.Value );
					if( face == -1 || edge == -1 || v1 == -1 || v2 == -1 )
						return false;
					key = System.Tuple.Create( type * 1000000 + face, edge, v1, v2 );
					break;
				}
				case GeodesicFamily.R:
				{
					int face = topology.GetLogicalElementIndex( ElementType.Face, InfinitySafe( cell.Center ) );
					int vertex = vertexIndex( td.GeodesicKeyVertex.Value );
					int e1 = edgeIndex( td.GeodesicKeyEdgeMid.Value ), e2 = edgeIndex( td.GeodesicKeyEdgeMid2.Value );
					if( face == -1 || vertex == -1 || e1 == -1 || e2 == -1 )
						return false;
					key = System.Tuple.Create( type * 1000000 + face, vertex, e1, e2 );
					break;
				}
				case GeodesicFamily.P:
				{
					int edge = edgeIndex( td.GeodesicKeyEdgeMid.Value );
					int vertex = vertexIndex( td.GeodesicKeyVertex.Value );
					if( edge == -1 || vertex == -1 )
						return false;
					key = System.Tuple.Create( type * 1000000, edge, vertex, -1 );
					break;
				}
			}

			int id;
			if( !cornerIds.TryGetValue( key, out id ) )
			{
				id = cornerIds.Count;
				cornerIds[key] = id;
			}
			td.GeodesicCornerId = id;
			return true;
		}

		/// <summary>
		/// Fill out which logical face corner some geodesic twist data cuts.
		/// A corner is identified by its logical face and its two logical edges.
		/// We also normalize the orientation, to head toward the edge with the lower logical index.
		/// That makes the orientation consistent for all twist data cutting the same logical corner.
		/// Returns false if we couldn't figure this out.
		/// </summary>
		private bool SetupGeodesicCorner( TwistData td, Cell cell, TopologyAnalyzer topology, Dictionary<System.Tuple<int, int, int, int>, int> cornerIds )
		{
			// NOTE: The topology analyzer identifies edges by transformed template midpoints, which is exactly how we got these.
			int face = topology.GetLogicalElementIndex( ElementType.Face, InfinitySafe( cell.Center ) );
			int back = topology.GetLogicalElementIndex( ElementType.Edge, InfinitySafe( td.GeodesicEdgeMidBack ) );
			int front = topology.GetLogicalElementIndex( ElementType.Edge, InfinitySafe( td.GeodesicEdgeMidFront ) );
			if( face == -1 || back == -1 || front == -1 || back == front )
				return false;

			if( front > back )
				td.FlipGeodesic();

			var key = System.Tuple.Create( -1, face, System.Math.Min( back, front ), System.Math.Max( back, front ) );
			int id;
			if( !cornerIds.TryGetValue( key, out id ) )
			{
				id = cornerIds.Count;
				cornerIds[key] = id;
			}
			td.GeodesicCornerId = id;
			return true;
		}

		/// <summary>
		/// Look up geodesic twist data by its center.
		/// </summary>
		private static TwistData FindGeodesicTwistData( GeodesicCenterLookup centers, Vector3D center )
		{
			return centers.Find( center );
		}

		/// <summary>
		/// A simple spatial hash for finding twist data by center (Euclidean tolerance, in the disk).
		/// Points very close to the boundary are skipped, since Euclidean distances get too small out there to tell points apart.
		/// That's fine for how we use this (linking twist data along geodesics), since the links we need are well inside the disk.
		/// </summary>
		private class GeodesicCenterLookup
		{
			private const double m_cellSize = 1e-4;
			private const double m_tolerance = 1e-6;
			private const double m_maxRadius = 0.999;
			private Dictionary<long, List<TwistData>> m_buckets = new Dictionary<long, List<TwistData>>();

			public GeodesicCenterLookup( IEnumerable<TwistData> all )
			{
				foreach( TwistData td in all )
				{
					if( td.Center.Abs() > m_maxRadius )
						continue;

					long key = Key( Index( td.Center.X ), Index( td.Center.Y ) );
					List<TwistData> list;
					if( !m_buckets.TryGetValue( key, out list ) )
					{
						list = new List<TwistData>();
						m_buckets[key] = list;
					}
					list.Add( td );
				}
			}

			private static long Index( double c ) { return (long)Math.Floor( c / m_cellSize ); }
			private static long Key( long i, long j ) { return i * 1000003 + j; }

			public TwistData Find( Vector3D p )
			{
				if( p.Abs() > m_maxRadius )
					return null;

				long i0 = Index( p.X ), j0 = Index( p.Y );
				for( long i = i0 - 1; i <= i0 + 1; i++ )
				for( long j = j0 - 1; j <= j0 + 1; j++ )
				{
					List<TwistData> list;
					if( !m_buckets.TryGetValue( Key( i, j ), out list ) )
						continue;
					foreach( TwistData td in list )
						if( td.Center.Compare( p, m_tolerance ) )
							return td;
				}
				return null;
			}
		}

		/// <summary>
		/// Here for backward compatibility.
		/// </summary>
		private void SetupTwistDataForCell_PreviewVersion( Cell cell, TwistData templateTwistData, bool reverse,
			Dictionary<Vector3D, TwistData> twistDataMap, IdentifiedTwistData collection )
		{
			TwistData transformedTwistData = TransformedTwistDataForCell( null, null, cell, templateTwistData, reverse );
			collection.TwistDataForDrawing.Add( transformedTwistData );
			if( m_stateCalcCells.Contains( cell ) )
				collection.TwistDataForStateCalcs.Add( transformedTwistData );

			transformedTwistData.IdentifiedTwistData = collection;
			twistDataMap[InfinitySafe( transformedTwistData.Center )] = transformedTwistData;
		}

		/// <summary>
		/// Here for backward compatibility.
		/// </summary>
		private void SetupTwistDataForFullPuzzle_PreviewVersion( TwistData[] templateTwistDataArray,
			Dictionary<Vector3D, TwistData> twistDataMap )
		{
			// Map to help track what is done.
			Dictionary<Vector3D, bool> usedMasterLocation = new Dictionary<Vector3D, bool>();

			foreach( Cell master in this.MasterCells )
			foreach( TwistData twistData in templateTwistDataArray )
			{
				// Avoid duplicate vertex/edge circles in our list.
				Vector3D centerNE = twistData.Center;
				centerNE = master.Isometry.Inverse().Apply( centerNE );
				if( usedMasterLocation.ContainsKey( centerNE ) )
					continue;
				usedMasterLocation[centerNE] = true;

				IdentifiedTwistData collection = new IdentifiedTwistData();
				collection.Index = this.AllTwistData.Count;
				this.AllTwistData.Add( collection );

				bool reverse = false;
				SetupTwistDataForCell_PreviewVersion( master, twistData, false, twistDataMap, collection );
				foreach( Cell slave in SlaveCells( master ) )
				{
					reverse = master.Reflected ^ slave.Reflected;
					SetupTwistDataForCell_PreviewVersion( slave, twistData, reverse, twistDataMap, collection );
				}
			}
		}

		/// <summary>
		/// Sets up the slicing circles and twisting on the full puzzle.
		/// </summary>
		private void SetupTwistDataForFullPuzzle( Tiling tiling, TopologyAnalyzer topology, TwistData[] templateTwistDataArray )
		{
			// In case this has been built before.
			m_twistDataNearTree.Reset( NearTree.GtoM( this.Config.Geometry ) );

			// This is a performance optimization, to avoid doing calculation that results in loops below.
			bool isSpherical = this.IsSpherical;

			// Map to help track what is done.
			Dictionary<Vector3D, TwistData> twistDataMap = new Dictionary<Vector3D, TwistData>();
			if( Config.Geodesic )
				SetupTwistDataForFullPuzzle_Geodesic( topology, templateTwistDataArray, twistDataMap );
			else if( Config.Version == Loader.VersionPreview )
				SetupTwistDataForFullPuzzle_PreviewVersion( templateTwistDataArray, twistDataMap );
			else if( Config.Version == Loader.VersionCurrent )
				SetupTwistDataForFullPuzzle_VersionCurrent( tiling, topology, templateTwistDataArray, twistDataMap );

			// Add opposite twisting circles for spherical puzzles.
			AddOppTwisters( twistDataMap );

			// Mark affected master cells and stickers.
			// For spherical, we need to do this for all twist data (because we draw everything instead of using textures).
			// For euclidean/hyperbolic, we only need to do this for the subset of twist data which will be used for state calcs.
			//
			// We do this in two passes. Marking the stickers is the expensive part, and for euclidean/hyperbolic,
			// we only need to keep around twist data for state calcs that touches masters (twist data that doesn't is
			// dropped below), so we mark masters first, and only mark stickers for twist data we will keep.
			// Each twist data's marking is independent, so we parallelize over all of them at once
			// (there can be many collections with only a few twist data each).
			TwistData[] toMark = this.AllTwistData.SelectMany( collection => isSpherical ?
				collection.TwistDataForDrawing :
				collection.TwistDataForStateCalcs ).ToArray();
			Parallel.For( 0, toMark.Length, i =>
			{
				// Mark all the affected master cells.
				foreach( Cell master in MasterCells )
					toMark[i].WillAffectMaster( master, isSpherical );
			} );

			// Optimization.
			// We only need to keep around twist data for state calcs that touches masters.  
			foreach( IdentifiedTwistData collection in this.AllTwistData )
			{
				collection.TwistDataForStateCalcs = 
					collection.TwistDataForStateCalcs.Where( 
						td => td.AffectedMasterCells != null &&
							  td.AffectedMasterCells.Count > 0 ).ToList();
			}

			toMark = this.AllTwistData.SelectMany( collection => isSpherical ?
				collection.TwistDataForDrawing :
				collection.TwistDataForStateCalcs ).ToArray();
			Parallel.For( 0, toMark.Length, i =>
			{
				// Mark all the affected stickers.
				// Again, for spherical, we have to do more than just the stateCalcCells.
				IEnumerable<Cell> cells = isSpherical ? this.AllCells : m_stateCalcCells;
				foreach( Cell cell in cells )
				foreach( Sticker sticker in cell.Stickers )
					toMark[i].WillAffectSticker( sticker, isSpherical );
			} );

			// Now build the near tree.
			foreach( KeyValuePair<Vector3D, TwistData> keyValuePair in twistDataMap )
			{
				// NearTree doesn't like NaN or +Inf
				Vector3D center = InfinitySafe( keyValuePair.Key );

				NearTreeObject nearTreeObject = new NearTreeObject();
				nearTreeObject.ID = keyValuePair.Value;
				nearTreeObject.Location = center;
				m_twistDataNearTree.InsertObject( nearTreeObject );
			}
		}
		
		/// <summary>
		/// For spherical puzzles, this will append antipodal twist data (if it exists).
		/// </summary>
		private void AddOppTwisters( Dictionary<Vector3D, TwistData> twistDataMap )
		{
			foreach( TwistData td in twistDataMap.Values )
			{
				if( td.Geodesic )
				{
					td.NumSlicesNoOpp = td.NumSlices;
					continue;
				}

				td.NumSlicesNoOpp = td.Circles.Length;
				if( !IsSpherical )
					continue;

				CircleNE firstCircle = td.Circles.First();
				Vector3D antipode = firstCircle.ReflectPoint( td.Center );
				antipode = InfinitySafe( antipode );

				TwistData anti;
				if( !twistDataMap.TryGetValue( antipode, out anti ) )
				{
					// For spherical puzzles, we need to set things to have one more layer.
					// (to support the slice beyond last circle).
					td.NumSlices = td.Circles.Length + 1;
					continue;
				}

				// Puzzles with non-regular colorings can be really weird with slicing,
				// e.g. the {3,5} 8C.  We just won't allow slicing if the antipodal-twist has any
				// identified twists that are not it or us (This will still allow hemi-puzzles to have slices).
				//
				// Another weirdness encountered with the {3,4} 4CA...  The identified antipodal twist had the
				// same twisting orientation, which makes the orientation of a slice-2 twist undefined.  
				// We need to avoid that situation too.
				bool allowed = true;
				foreach( TwistData identified in anti.IdentifiedTwistData.TwistDataForDrawing )
				{
					// It
					if( identified == anti )
						continue;

					// Us
					if( InfinitySafe( identified.Center ) == InfinitySafe( td.Center ) )
					{
						// As noted above, we must also have opposite orientation to be allowed.
						if( anti.Reverse ^ td.Reverse )
							continue;
					}

					allowed = false;
					break;
				}
				if( !allowed )
					continue;

				// Add opposite twist data.
				List<CircleNE> list = td.Circles.ToList();
				foreach( CircleNE opp in anti.Circles )
				{
					CircleNE clone = opp.Clone();
					clone.CenterNE = firstCircle.CenterNE;
					list.Add( clone );
				}

				// ZZZ - move this block to a function and call for all twist data (for safety).
				{
					// Sort
					// We transform all the circles to the origin, then sort by their radius.
					Mobius toOrigin = new Mobius();
					toOrigin.Isometry( Geometry.Spherical, 0, -firstCircle.CenterNE );
					list = list.OrderBy( c =>
						{
							CircleNE clone = c.Clone();
							clone.Transform( toOrigin );
							return clone.Radius;
						} ).ToList();

					// Remove dupes.
					// The equality comparer wasn't working for lines if I didn't normalize them first.
					// I don't really want to do that inside the comparer, since it edits the objects.
					foreach( CircleNE c in list )
						if( c.IsLine )
							c.NormalizeLine();
					td.Circles = list.Distinct( new CircleNE_EqualityComparer() ).ToArray();
				}

				// For spherical puzzles, we need to set things to have one more layer.
				// (to support the slice beyond last circle).
				td.NumSlices = td.Circles.Length + 1;
			}
		}

		private void SetupCellNearTree( Dictionary<Vector3D, Cell> cellMap )
		{
			m_cellNearTree.Reset( NearTree.GtoM( this.Config.Geometry ) );

			/* Interestingly, building this way led to infinite recursion during lookups (when not running through the debugger).
			 * Maybe the neartree likes the vectors added in a particular order?
			 * Maybe the points of tiny cells get too close together, so putting in a dictionary first weeds some out?
			 * I don't know.
			 * 
			foreach( Cell master in this.MasterCells )
			{
				NearTreeObject nearTreeObject = new NearTreeObject();
				nearTreeObject.ID = master;
				nearTreeObject.Location = master.Center;
				m_cellNearTree.InsertObject( nearTreeObject );

				foreach( Cell slave in this.SlaveCells( master ) )
				{
					nearTreeObject.ID = slave;
					nearTreeObject.Location = slave.Center;
					m_cellNearTree.InsertObject( nearTreeObject );
				}
			}*/

			// Now build the near tree.
			foreach( KeyValuePair<Vector3D, Cell> keyValuePair in cellMap )
			{
				// NearTree doesn't like NaN or +Inf
				Vector3D center = InfinitySafe( keyValuePair.Key );

				NearTreeObject nearTreeObject = new NearTreeObject();
				nearTreeObject.ID = keyValuePair.Value;
				nearTreeObject.Location = center;
				m_cellNearTree.InsertObject( nearTreeObject );
			}
		}

		/// <summary>
		/// Find the closest cocentric slicing circles to a location.
		/// NOTE: The location should not be transformed by any mouse movements.
		/// </summary>
		internal TwistData ClosestTwistingCircles( Vector3D location )
		{
			NearTreeObject nearTreeObject;
			bool found = m_twistDataNearTree.FindNearestNeighbor( out nearTreeObject, location, double.MaxValue );
			if( !found )
				return null;

			TwistData result = (TwistData)nearTreeObject.ID;
			return result;
		}

		/// <summary>
		/// For systolic puzzles, find the systole closest to a location.
		/// The pants with the closest center does not necessarily own the closest systole,
		/// so we look at the systoles of all nearby pants.
		///
		/// Each systole lift borders pants on both of its sides, so the same twist can be reached from several pants
		/// (with the twist direction reversed for pants on opposite sides). When the closest systole is shared,
		/// we prefer pants on the same side of it as the location, then the closest pants center.
		/// When the location is inside a pants hexagon, this matches the old behavior.
		///
		/// NOTE: The location should not be transformed by any mouse movements.
		/// </summary>
		internal TwistData ClosestSystole( Vector3D location, out int geodesicSeg )
		{
			geodesicSeg = -1;
			TwistData nearest = ClosestTwistingCircles( location );
			if( nearest == null || nearest.Pants == null )
				return nearest;

			// Bound the search.
			// Every systole lift is covered by hexagon segments, so if a systole is at distance δ from the location,
			// some pants bordering it has its center within δ + R (R the hexagon circumradius).
			// The best systole is at most d0 + R away (d0 the distance to the nearest pants center), so d0 + 2R suffices.
			Polygon hex = nearest.Pants.Hexagon;
			double d0 = HyperbolicDistance( location, hex.Center );
			double R = hex.Segments.Max( s => HyperbolicDistance( hex.Center, s.P1 ) );
			NearTreeObject[] closeObjects;
			if( !m_twistDataNearTree.FindCloseObjects( out closeObjects, location, d0 + 2 * R + 1e-6 ) )
				closeObjects = new NearTreeObject[0];

			TwistData best = null;
			double bestDist = double.MaxValue;
			bool bestSameSide = false;
			double bestCenterDist = double.MaxValue;
			IEnumerable<TwistData> candidates = closeObjects.Select( o => (TwistData)o.ID ).Concat( new TwistData[] { nearest } );
			foreach( TwistData td in candidates )
			{
				if( td.Pants == null )
					continue;

				double centerDist = HyperbolicDistance( location, td.Pants.Hexagon.Center );
				foreach( int seg in Pants.GeodesicSegs )
				{
					double d = td.Pants.DistanceToGeodesic( seg, location );
					bool sameSide = td.Pants.OnHexagonSideOfGeodesic( seg, location );

					bool better;
					if( !Tolerance.Equal( d, bestDist ) )
						better = d < bestDist;
					else if( sameSide != bestSameSide )
						better = sameSide;
					else
						better = centerDist < bestCenterDist;

					if( better )
					{
						best = td;
						geodesicSeg = seg;
						bestDist = d;
						bestSameSide = sameSide;
						bestCenterDist = centerDist;
					}
				}
			}

			return best;
		}

		/// <summary>
		/// For geodesic puzzles, find the geodesic closest to a location.
		/// onLeft says which side of it (relative to its canonical orientation) the location is on.
		///
		/// Twist data centers are spaced at most GeodesicSpacing apart along every lift, so if a geodesic is at distance δ from the location,
		/// some twist data on it has its center within δ + spacing/2. The best geodesic is no further than the one through the nearest center,
		/// so a search radius of d0 + spacing/2 suffices (d0 the distance to the nearest center).
		///
		/// NOTE: The location should not be transformed by any mouse movements.
		/// </summary>
		internal TwistData ClosestGeodesic( Vector3D location, out bool onLeft )
		{
			onLeft = true;
			TwistData nearest = ClosestTwistingCircles( location );
			if( nearest == null || !nearest.Geodesic )
				return nearest;

			double d0 = HyperbolicDistance( location, nearest.Center );
			NearTreeObject[] closeObjects;
			if( !m_twistDataNearTree.FindCloseObjects( out closeObjects, location, d0 + nearest.GeodesicSpacing / 2 + 1e-6 ) )
				closeObjects = new NearTreeObject[0];

			TwistData best = null;
			double bestDist = double.MaxValue;
			double bestCenterDist = double.MaxValue;
			IEnumerable<TwistData> candidates = closeObjects.Select( o => (TwistData)o.ID ).Concat( new TwistData[] { nearest } );
			foreach( TwistData td in candidates )
			{
				if( !td.Geodesic )
					continue;

				double signedDist = td.Axis.SignedDistance( location );
				double d = System.Math.Abs( signedDist );
				double centerDist = HyperbolicDistance( location, td.Center );

				bool better;
				if( !Tolerance.Equal( d, bestDist ) )
					better = d < bestDist;
				else
					better = centerDist < bestCenterDist;

				if( better )
				{
					best = td;
					bestDist = d;
					bestCenterDist = centerDist;
					onLeft = signedDist >= 0;
				}
			}

			return best;
		}

		private static double HyperbolicDistance( Vector3D p1, Vector3D p2 )
		{
			Mobius m = new Mobius();
			m.Isometry( Geometry.Hyperbolic, 0, -p1 );
			return DonHatch.e2hNorm( m.Apply( p2 ).Abs() );
		}

		/// <summary>
		/// Find the closest cell to a location.
		/// NOTE: The location should not be transformed by any mouse movements.
		/// </summary>
		internal Cell ClosestCell( Vector3D location )
		{
			NearTreeObject nearTreeObject;
			bool found = m_cellNearTree.FindNearestNeighbor( out nearTreeObject, location, double.MaxValue );
			if( !found )
				return null;

			Cell result = (Cell)nearTreeObject.ID;
			return result;
		}

		private NearTree m_twistDataNearTree = new NearTree();
		private NearTree m_cellNearTree = new NearTree();

		/// <summary>
		/// Marks all the cells we'll need to use for state calcs.
		/// </summary>
		private void MarkCellsForStateCalcs( Tiling tiling, Dictionary<Vector3D, Cell> cells, 
			TwistData[] templateTwistDataArray, TopologyAnalyzer topology )
		{
			m_stateCalcCells.Clear();
			m_stateCalcCellSet.Clear();
			List<Cell> result = new List<Cell>();
			result.AddRange( this.MasterCells );

			// Special handlinng for systolic.
			// ZZZ - I wonder if this should be the approach in the normal case too (cycling through 
			//		 masters first and slaves second), but fear changing the existing behavior.
			//		 After all, any slave twist will also result in some master twist.
			//		 This might speed up code below, and get rid of the complexity of the "hotTwists" code.
			HashSet<Vector3D> complete = new HashSet<Vector3D>();
			if( this.Config.Systolic || this.Config.Geodesic )
			{
				// Get all twist data attached to master cells.
				List<TwistData> toCheck = new List<TwistData>();
				foreach( TwistData twistData in templateTwistDataArray )
				foreach( Cell master in this.MasterCells )
				{
					bool dummy = false;
					TwistData transformed = TransformedTwistDataForCell( tiling, topology, master, twistData, dummy );
					if( transformed == null || complete.Contains( transformed.Center ) )
						continue;
					complete.Add( transformed.Center );
					toCheck.Add( transformed );
				}

				Cell[] allSlaves = AllSlaveCells.ToArray();
				Parallel.For( 0, allSlaves.Length, i =>
				{
					Cell slave = allSlaves[i];
					foreach( TwistData td in toCheck )
					{
						if( td.WillAffectCell( slave, this.IsSpherical ) )
						{
							// List.Add isn't thread safe (adds could be lost, or nulls slip in).
							lock( result )
								result.Add( slave );
							break;
						}
					}
				} );

				// In debugging, sometimes nulls would slip in. That was from adding to the list in parallel without a lock.
				m_stateCalcCells = result.Distinct().Where( c => c != null ).ToList();
				m_stateCalcCellSet = new HashSet<Cell>( m_stateCalcCells );
				return;
			}

			List<TwistData> hotTwists = new List<TwistData>();
			foreach( TwistData twistData in templateTwistDataArray )
			foreach( Cell slave in this.AllSlaveCells )
			{
				bool dummy = false;
				TwistData transformed = TransformedTwistDataForCell( tiling, topology, slave, twistData, dummy );
				if( transformed == null || complete.Contains( transformed.Center ) )
					continue;
				complete.Add( transformed.Center );

				foreach( Cell master in this.MasterCells )
				{
					if( transformed.WillAffectCell( master, this.IsSpherical ) )
					{
						result.Add( slave );
						hotTwists.Add( transformed );
						break;
					}
				}
			}

			// Any slaves this twist data touches also have the potential to affect this master.
			// ZZZ - This ends up adding extraneous cells on {7,3}, assuming only 1/7th turn twists.
			//		 If we allowed 3/7th turn twists, it wouldn't be extraneous though.
			// ZZZ - Nested foreach loops are really slow here.
			Parallel.ForEach( AllSlaveCells, slave =>
			{
				foreach( TwistData td in hotTwists )
					if( td.WillAffectCell( slave, this.IsSpherical ) )
					{
						// List.Add isn't thread safe.
						lock( result )
							result.Add( slave );
						break;
					}
			} );

			// We have to special case things for IRP puzzles with no slicing,
			// since StateCalc cells will then not include all cells adjacent to masters.
			// (We rely on StateCalc cells when building up the IRP geometry).
			// In this block, we just grab masters + incident cells.
			// NOTE: This is what we initially did for all puzzles, but it was not enough for {3,7} puzzles.
			if( this.HasValidIRPConfig && this.MasterCells.Count == result.Count )
			{
				foreach( Cell master in this.MasterCells )
				{
					// ZZZ - could throw.  But what would I do in that case anyway?
					Tile masterTile = tiling.TilePositions[master.Center];

					List<Tile> masterTileAsList = new List<Tile>();
					masterTileAsList.Add( masterTile );
					foreach( Tile t in masterTileAsList.Concat( masterTile.EdgeIncidences.Concat( masterTile.VertexIndicences ) ) )
					{
						Cell c = cells[t.Center];
						result.Add( c );
					}
				}
			}

			m_stateCalcCells = result.Distinct().ToList();
			m_stateCalcCellSet = new HashSet<Cell>( m_stateCalcCells );
		}

		private List<Cell> m_stateCalcCells;
		private HashSet<Cell> m_stateCalcCellSet;

		private enum SurfaceDataState
		{
			NotPrepared,
			Prepared,
			Failed
		}
		private SurfaceDataState m_surfaceDataState = SurfaceDataState.NotPrepared;
		private readonly object m_surfaceDataLock = new object();

		/// <summary>
		/// Prepares the surface data if it hasn't been already (this is deferred from Build because it can be slow).
		/// Returns false if the puzzle has no surface, or if preparing the surface data failed.
		/// </summary>
		public bool EnsureSurfaceData()
		{
			if( !this.HasSurfaceConfig )
				return false;

			lock( m_surfaceDataLock )
			{
				if( m_surfaceDataState == SurfaceDataState.NotPrepared )
				{
					try
					{
						PrepareSurfaceData();
						m_surfaceDataState = SurfaceDataState.Prepared;
					}
					catch( System.Exception ex )
					{
						Log.Error( "Failed to prepare surface data.\n" + ex.Message );
						ClearSurfaceVars();
						if( Config.SurfaceConfig.Surface == Surface.Dini )
							Dini = CalcDiniParams();
						m_surfaceDataState = SurfaceDataState.Failed;
					}
				}

				return m_surfaceDataState == SurfaceDataState.Prepared;
			}
		}

		private void PrepareSurfaceData()
		{
			ClearSurfaceVars();
			if( !this.HasSurfaceConfig )
				return;

			SurfaceConfig sc = Config.SurfaceConfig;
			Geometry g = Geometry.Euclidean;
			if( sc.Surface == Surface.Dini )
			{
				PrepareDiniSurfaceData();
				return;
			}

			if( sc.Surface == Surface.Mesh )
			{
				PrepareMeshSurfaceData();
				return;
			}

			if( sc.Surface == Surface.Sphere || sc.Surface == Surface.Boys )
			{
				// Build a polygon with arc segments that will make a circle.
				Segment seg = Segment.Arc( 
					new Vector3D( 1, 0 ), 
					new Vector3D( Math.Sqrt( 0.5 ), Math.Sqrt( 0.5 ) ), 
					new Vector3D( 0, 1 ) );
				List<Segment> segs = new List<Segment>();
				for( int i=0; i<4; i++ )
				{
					Mobius m = new Mobius();
					m.Isometry( Geometry.Euclidean, Math.PI * i / 2, new Complex() );
					Segment clone = seg.Clone();
					clone.Transform( m );
					segs.Add( clone );
				}

				SurfacePoly = new Polygon();
				SurfacePoly.Segments = segs;
				SurfaceRenderingCells = AllCells.ToArray();
				g = Geometry.Spherical; // This will make the texture verts get calculated correctly.
			}
			else
			{
				int p = Config.P;
				int q = Config.Q;
				Vector3D b1 = new Vector3D( sc.Basis1X.Dist( p, q ), sc.Basis1Y.Dist( p, q ) );
				Vector3D b2 = new Vector3D( sc.Basis2X.Dist( p, q ), sc.Basis2Y.Dist( p, q ) );

				// Mark the cells we need to render the surface.
				SurfacePoly = Polygon.FromPoints( new Vector3D[] { new Vector3D(), b1, b1 + b2, b2 } );
				SurfaceRenderingCells = AllCells.Where( c => SurfacePoly.Intersects( c.Boundary ) ).ToArray();
			}

			// Setup texture coords.
			int lod = 6;
			SurfaceTextureCoords = TextureHelper.TextureCoords( SurfacePoly, g, (int)Math.Pow( 2.0, lod ) );

			SurfaceElementIndices = TextureHelper.CalcElementIndices( SurfacePoly, lod )[lod];
			Vector3D[] mergedCoords;
			int[] mergedIndices;
			TextureHelper.MergeVerts( SurfaceTextureCoords, SurfaceElementIndices, out mergedCoords, out mergedIndices );
			SurfaceTextureCoords = mergedCoords;
			SurfaceElementIndices = mergedIndices;

			// For each triangle of the surface, cache the closest twisting data.
			List<TwistData> elementTwistData1 = new List<TwistData>();
			List<TwistData> elementTwistData2 = new List<TwistData>();
			List<bool> elementOnLeft1 = new List<bool>();
			List<bool> elementOnLeft2 = new List<bool>();
			int[] elements = SurfaceElementIndices;
			for( int i = 0; i < elements.Length; i++ )
			{
				if( i % 3 != 0 )
					continue;

				Vector3D p1 = SurfaceTextureCoords[elements[i + 0]];
				Vector3D p2 = SurfaceTextureCoords[elements[i + 1]];
				Vector3D p3 = SurfaceTextureCoords[elements[i + 2]];
				Vector3D avg = (p1 + p2 + p3) / 3;

				bool onLeft;
				TwistData td = ClosestTwistDataForSurface( avg, out onLeft );
				elementTwistData1.Add( td );
				elementOnLeft1.Add( onLeft );

				// We have two patches for the sphere.
				if( Config.SurfaceConfig.Surface == Surface.Sphere )
				{
					Mobius m = new Mobius();
					m.Elliptic( Geometry.Spherical, Complex.ImaginaryOne, Math.PI );
					avg = m.Apply( avg );

					td = ClosestTwistDataForSurface( avg, out onLeft );
					elementTwistData2.Add( td );
					elementOnLeft2.Add( onLeft );
				}
			}
			SurfaceElementTwistData1 = elementTwistData1.ToArray();
			SurfaceElementTwistData2 = elementTwistData2.ToArray();
			SurfaceElementOnLeft1 = elementOnLeft1.ToArray();
			SurfaceElementOnLeft2 = elementOnLeft2.ToArray();
		}

		/// <summary>
		/// Dini's surface needs its own setup.
		/// 
		/// The horizontal diameter of the disk becomes the axis of the surface (the spirals go up around it),
		/// and the upper half of the disk out to a hypercycle becomes the surface.
		/// The puzzle repeats along the axis with period DiniPeriod, and we choose the pitch of the surface
		/// so that DiniTurns turns of the surface make up one period.
		/// 
		/// A long strip of the disk gets badly compressed toward the boundary, so we break each period into 
		/// patches (one per turn), each of which gets its own texture rendered after translating the patch 
		/// to be centered at the origin. All patches share the same mesh/texture coordinates.
		/// Additional periods (DiniRepeats) reuse the same textures, since the puzzle is periodic.
		/// </summary>
		/// <summary>
		/// The (cheap) Dini parameters, which we calculate at build time since the view setup depends on them.
		/// </summary>
		private DiniParams CalcDiniParams()
		{
			SurfaceConfig sc = Config.SurfaceConfig;
			DiniParams dini = new DiniParams();
			dini.Period = sc.DiniPeriod > 0 ? sc.DiniPeriod : 6 * DonHatch.acosh( 1 + 2 * Math.Cos( 2 * Math.PI / 7 ) );
			dini.Turns = sc.DiniTurns > 0 ? sc.DiniTurns : 3;
			int repeats = sc.DiniRepeats > 0 ? sc.DiniRepeats : 1;
			dini.B = dini.Period / ( 2 * Math.PI * dini.Turns );
			if( dini.B >= 1 )
				throw new System.Exception( "DiniTurns is too small for this period. The pitch b must be less than 1." );
			dini.A = Math.Sqrt( 1 - dini.B * dini.B );
			dini.SMax = DonHatch.asinh( dini.A / dini.B );
			dini.NumPatches = dini.Turns;
			dini.Repeats = repeats;
			dini.HalfLength = dini.Period / dini.Turns / 2;
			return dini;
		}

		private void PrepareDiniSurfaceData()
		{
			DiniParams dini = CalcDiniParams();
			Dini = dini;

			double h = dini.HalfLength;
			double sMax = dini.SMax;

			// Boundary of the centered patch, which we use for the bounding box of the texture.
			List<Vector3D> boundary = new List<Vector3D>();
			int nb = 50;
			for( int i = 0; i <= nb; i++ ) boundary.Add( R3.Geometry.Surface.FermiToDisk( -h + 2 * h * i / nb, 0 ) );
			for( int i = 1; i <= nb; i++ ) boundary.Add( R3.Geometry.Surface.FermiToDisk( h, sMax * i / nb ) );
			for( int i = 1; i <= nb; i++ ) boundary.Add( R3.Geometry.Surface.FermiToDisk( h - 2 * h * i / nb, sMax ) );
			for( int i = 1; i < nb; i++ ) boundary.Add( R3.Geometry.Surface.FermiToDisk( -h, sMax - sMax * i / nb ) );
			SurfacePoly = Polygon.FromPoints( boundary.ToArray() );

			// Mesh in (t,v) coordinates, where v is the Dini surface parameter.
			// Near the axis, the surface spirals around infinitely, so we space v logarithmically.
			int nt = 96, nv = 64;
			double vMin = 0.003, vMax = Math.PI / 2;
			List<Vector3D> coords = new List<Vector3D>();
			for( int j = 0; j <= nv; j++ )
			{
				double v = vMin * Math.Pow( vMax / vMin, (double)j / nv );
				double s = DonHatch.asinh( dini.A * Math.Sin( v ) / dini.B );
				for( int i = 0; i <= nt; i++ )
				{
					double t = -h + 2 * h * i / nt;
					coords.Add( R3.Geometry.Surface.FermiToDisk( t, s ) );
				}
			}

			List<int> elements = new List<int>();
			System.Action<int, int, int> addTri = ( i1, i2, i3 ) =>
			{
				// Keep triangles CCW in the disk.
				Vector3D p1 = coords[i1], p2 = coords[i2], p3 = coords[i3];
				double cross = ( p2 - p1 ).X * ( p3 - p1 ).Y - ( p2 - p1 ).Y * ( p3 - p1 ).X;
				if( cross >= 0 )
					elements.AddRange( new int[] { i1, i2, i3 } );
				else
					elements.AddRange( new int[] { i1, i3, i2 } );
			};
			for( int j = 0; j < nv; j++ )
			for( int i = 0; i < nt; i++ )
			{
				int i00 = j * ( nt + 1 ) + i;
				int i10 = i00 + 1;
				int i01 = i00 + nt + 1;
				int i11 = i01 + 1;
				addTri( i00, i10, i11 );
				addTri( i00, i11, i01 );
			}
			SurfaceTextureCoords = coords.ToArray();
			SurfaceElementIndices = elements.ToArray();

			// Per-patch rendering cells and twist data.
			Complex[] cellCenters = AllCells.Select( c => c.Boundary.Center.ToComplex() ).ToArray();
			Cell[] allCells = AllCells.ToArray();
			double cellRadius = DonHatch.acosh( 1 / ( Math.Tan( Math.PI / Config.P ) * Math.Tan( Math.PI / Config.Q ) ) );
			double patchRadius = DonHatch.acosh( Math.Cosh( h ) * Math.Cosh( sMax ) );
			System.Func<Complex, Complex, double> hDist = ( z1, z2 ) =>
			{
				double r = ( ( z1 - z2 ) / ( 1 - Complex.Conjugate( z2 ) * z1 ) ).Magnitude;
				if( r >= 1 ) return double.MaxValue;
				return 2 * DonHatch.atanh( r );
			};

			SurfacePatchCells = new Cell[dini.NumPatches][];
			SurfacePatchTwistData = new TwistData[dini.NumPatches][];
			SurfacePatchOnLeft = new bool[dini.NumPatches][];
			for( int k = 0; k < dini.NumPatches; k++ )
			{
				double offset = dini.PatchOffset( k );
				Complex patchCenter = R3.Geometry.Surface.FermiToDisk( offset, 0 ).ToComplex();
				List<Cell> patchCells = new List<Cell>();
				for( int i = 0; i < allCells.Length; i++ )
				{
					if( hDist( cellCenters[i], patchCenter ) < patchRadius + cellRadius * 1.1 )
						patchCells.Add( allCells[i] );
				}
				SurfacePatchCells[k] = patchCells.ToArray();

				// The near tree lookups are read-only, so we can do these in parallel.
				Mobius toOriginal = R3.Geometry.Surface.TranslateAlongDiameter( offset );
				int[] els = SurfaceElementIndices;
				TwistData[] twistData = new TwistData[els.Length / 3];
				bool[] onLeft = new bool[els.Length / 3];
				System.Threading.Tasks.Parallel.For( 0, twistData.Length, t =>
				{
					int i = 3 * t;
					Vector3D avg = ( coords[els[i]] + coords[els[i + 1]] + coords[els[i + 2]] ) / 3;
					twistData[t] = ClosestTwistDataForSurface( toOriginal.Apply( avg ), out onLeft[t] );
				} );
				SurfacePatchTwistData[k] = twistData;
				SurfacePatchOnLeft[k] = onLeft;
			}

			SurfaceRenderingCells = SurfacePatchCells[0];
			SurfaceElementTwistData1 = SurfacePatchTwistData[0];
			SurfaceElementTwistData2 = new TwistData[0];
			SurfaceElementOnLeft1 = SurfacePatchOnLeft[0];
			SurfaceElementOnLeft2 = new bool[0];
		}

		public class DiniParams
		{
			public double Period;		// Hyperbolic length of the deck translation along the axis.
			public int Turns;			// Turns of the surface per period.
			public double A, B;			// Dini parameters, with a^2 + b^2 = 1.
			public double SMax;			// Max distance from the axis (the cuspidal edge).
			public int NumPatches;		// We use one patch (and texture) per turn.
			public int Repeats;			// Number of periods to draw. Since the puzzle is periodic, these reuse the patch textures.
			public double HalfLength;	// Half the length of a patch along the axis.

			/// <summary>
			/// Offset along the axis of the center of patch k.
			/// Patches are centered around the origin.
			/// </summary>
			public double PatchOffset( int k )
			{
				return ( 2 * k + 1 - NumPatches ) * HalfLength;
			}

			/// <summary>
			/// Offset along the axis for repeat r (repeats are centered around the origin).
			/// </summary>
			public double RepeatOffset( int r )
			{
				return ( r - ( Repeats - 1 ) / 2.0 ) * Period;
			}
		}

		public DiniParams Dini { get; private set; }

		/// <summary>
		/// Load a precomputed surface mesh.
		/// File format (one record per line, '#' comments allowed):
		///		v x y z w						a vertex in S^3 (or R^4)
		///		f i j k u0 v0 u1 v1 u2 v2		a triangle (0-based vertex indices) with Poincare disk texture coords per corner
		/// The texture coords must be lifts of points on the puzzle surface, consistent within each triangle,
		/// and triangles should be CCW in the disk.
		/// </summary>
		private void PrepareMeshSurfaceData()
		{
			string path = System.IO.Path.Combine( Utils.StandardPaths.SurfacesDir, Config.SurfaceConfig.MeshFile );
			List<Vector3D> verts = new List<Vector3D>();
			List<Vector3D> coords = new List<Vector3D>();
			List<Vector3D> cornerVerts = new List<Vector3D>();
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			foreach( string rawLine in System.IO.File.ReadLines( path ) )
			{
				string line = rawLine.Trim();
				if( line.Length == 0 || line.StartsWith( "#" ) )
					continue;
				string[] s = line.Split( new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );
				if( s[0] == "v" )
				{
					verts.Add( new Vector3D( double.Parse( s[1], inv ), double.Parse( s[2], inv ), double.Parse( s[3], inv ), double.Parse( s[4], inv ) ) );
				}
				else if( s[0] == "f" )
				{
					for( int c = 0; c < 3; c++ )
					{
						cornerVerts.Add( verts[int.Parse( s[1 + c] )] );
						coords.Add( new Vector3D( double.Parse( s[4 + 2 * c], inv ), double.Parse( s[5 + 2 * c], inv ) ) );
					}
				}
			}

			SurfaceTextureCoords = coords.ToArray();
			SurfaceMeshVerts = cornerVerts.ToArray();
			SurfaceElementIndices = Enumerable.Range( 0, coords.Count ).ToArray();

			// Bounding box of the texture coords, which is what we render into the texture.
			double minX = coords.Min( v => v.X ), maxX = coords.Max( v => v.X );
			double minY = coords.Min( v => v.Y ), maxY = coords.Max( v => v.Y );
			SurfacePoly = Polygon.FromPoints( new Vector3D[] {
				new Vector3D( minX, minY ), new Vector3D( maxX, minY ), new Vector3D( maxX, maxY ), new Vector3D( minX, maxY ) } );
			// Only render cells near the texture coords (otherwise twisting would be slow).
			double cellRadius = DonHatch.acosh( 1 / ( Math.Tan( Math.PI / Config.P ) * Math.Tan( Math.PI / Config.Q ) ) );
			Vector3D[] samples = coords.Where( ( v, i ) => i % 3 == 0 ).ToArray();
			System.Func<Vector3D, Vector3D, double> hDist = ( a, b ) =>
			{
				Complex z1 = a.ToComplex(), z2 = b.ToComplex();
				double r = ( ( z1 - z2 ) / ( 1 - Complex.Conjugate( z2 ) * z1 ) ).Magnitude;
				return r >= 1 ? double.MaxValue : 2 * DonHatch.atanh( r );
			};
			SurfaceRenderingCells = AllCells.Where( c => samples.Any( v => hDist( c.Boundary.Center, v ) < 2 * cellRadius ) ).ToArray();

			List<TwistData> twistData = new List<TwistData>();
			List<bool> sides = new List<bool>();
			for( int i = 0; i < coords.Count; i += 3 )
			{
				bool onLeft;
				twistData.Add( ClosestTwistDataForSurface( ( coords[i] + coords[i + 1] + coords[i + 2] ) / 3, out onLeft ) );
				sides.Add( onLeft );
			}
			SurfaceElementTwistData1 = twistData.ToArray();
			SurfaceElementTwistData2 = new TwistData[0];
			SurfaceElementOnLeft1 = sides.ToArray();
			SurfaceElementOnLeft2 = new bool[0];
		}

		/// <summary>
		/// For Surface.Mesh, the S^3 position of each texture coordinate (parallel to SurfaceTextureCoords).
		/// </summary>
		public Vector3D[] SurfaceMeshVerts { get; private set; }
		public Cell[][] SurfacePatchCells { get; private set; }
		public TwistData[][] SurfacePatchTwistData { get; private set; }

		/// <summary>
		/// For geodesic puzzles, which side of the closest geodesic each surface triangle is on (parallel to the twist data arrays).
		/// </summary>
		public bool[][] SurfacePatchOnLeft { get; private set; }
		public bool[] SurfaceElementOnLeft1 { get; private set; }
		public bool[] SurfaceElementOnLeft2 { get; private set; }

		/// <summary>
		/// The twist data to use for picking at a location on a surface.
		/// For geodesic puzzles, this is the closest geodesic (and which side of it we are on).
		/// </summary>
		private TwistData ClosestTwistDataForSurface( Vector3D location, out bool onLeft )
		{
			onLeft = true;
			if( Config.Geodesic )
				return ClosestGeodesic( location, out onLeft );
			return ClosestTwistingCircles( location );
		}

		private void ClearSurfaceVars()
		{
			Dini = null;
			SurfaceMeshVerts = null;
			SurfacePatchCells = null;
			SurfacePatchTwistData = null;
			SurfacePatchOnLeft = null;
			SurfaceElementOnLeft1 = null;
			SurfaceElementOnLeft2 = null;
			SurfacePoly = null;
			SurfaceTextureCoords = null;
			SurfaceElementIndices = null;
			SurfaceElementTwistData1 = null;
			SurfaceElementTwistData2 = null;
		}

		public Polygon SurfacePoly { get; private set; }

		public Vector3D[] SurfaceTextureCoords { get; private set; }
		public int[] SurfaceElementIndices { get; private set; }
		public TwistData[] SurfaceElementTwistData1 { get; private set; }
		public TwistData[] SurfaceElementTwistData2 { get; private set; }

		/// <summary>
		/// Whether we have a valid IRP data file configured.
		/// </summary>
		public bool HasValidIRPConfig 
		{
			get
			{
				IRPConfig irpConfig = this.Config.IRPConfig;
				if( irpConfig == null || string.IsNullOrEmpty( irpConfig.DataFile ) )
					return false;
				return true;
			}
		}

		public bool HasValidSkewConfig
		{
			get
			{
				Skew4DConfig skewConfig = this.Config.Skew4DConfig;
				return skewConfig != null;
			}
		}

		private Polygon[] BuildSkewGeometry()
		{
			switch( this.Config.Skew4DConfig.Polytope )
			{
				case Polytope.Duoprism:
				{
					int num = (int)Math.Sqrt( this.Config.ExpectedNumColors );
					return SkewPolyhedron.BuildDuoprism( num );
				}
				case Polytope.Runcinated5Cell:
					return SkewPolyhedron.BuildRuncinated5Cell();
				case Polytope.Bitruncated5Cell:
					return SkewPolyhedron.BuildBitruncated5Cell();
			}

			throw new System.Exception( "Unknown skew polytope." );
		}

		private void LoadIRP( IStatusCallback callback )
		{
			this.HasSkew = this.OnlySkew = false;
			if( !this.HasValidIRPConfig && !this.HasValidSkewConfig )
				return;

			callback.Status( string.Format( "\tValid IRP Config = {0}, Valid Skew Config = {1}", this.HasValidIRPConfig, this.HasValidSkewConfig ) );

			IRPConfig irpConfig = null;
			VRMLInfo info = null;

			Polygon[] polygons = null;
			if( this.HasValidIRPConfig )
			{
				irpConfig = this.Config.IRPConfig;
				string path = System.IO.Path.Combine( Utils.StandardPaths.IrpDir, irpConfig.DataFile );
				info = VRML.LoadIRP( path );
				polygons = info.Polygons;
				callback.Status( "\tGeometry loaded." );
			}
			else if( this.HasValidSkewConfig )
			{
				polygons = BuildSkewGeometry();
				callback.Status( "\tGeometry built." );
			}

			List<Cell> irps = new List<Cell>();
			foreach( Polygon poly in polygons )
			{
				CircleNE dummy = new CircleNE();
				Cell cell = new Cell( poly, dummy );
				irps.Add( cell );
			}

			// ZZZ - Taking this out for now.
			//if( irps.Count != this.MasterCells.Count || irps.Count == 0 )
			//	throw new Exception( string.Format( "IRP had {0} cells, but the puzzle has {1}", irps.Count, this.MasterCells.Count ) );

			//
			// Now we need to assign the IRP cells to the correct master cells.
			// We also need to get them into the correct positions (reflection + rotation),
			// so that they fit together in the same manner as our Master cells.
			//

			Cell irp = irps[0];
			if( this.HasValidIRPConfig )
			{
				irp = irps[irpConfig.FirstTile];
				if( irpConfig.Reflect )
					irp.Boundary.Reverse();
				if( irpConfig.Rotate > 0 )
					irp.Boundary.Cycle( irpConfig.Rotate );
			}

			irp.IndexOfMaster = 0;
			CreatePickInfo( irp );

			// We use a lack of identifications to mean this IRP is for viewing only!
			// There is no good coloring for the associated hyperbolic tiling.
			if( this.Config.Identifications == null || this.Config.Identifications.Count == 0 )
			{
				this.OnlySkew = true;
				int index = 0;
				for( int i = 0; i < irps.Count; i++ )
				{
					irps[i].IndexOfMaster = index;
					index++;	// We do this because of the weird 256-tile {3,8}b.
					if( index >= this.MasterCells.Count )
						index = 0;
				}
				callback.Status( "\tFor viewing only!" );
			}
			else
			{
				// We have a good hyperbolic coloring, so make the IRP tiling match up with it.
				List<Cell> working = new List<Cell>();
				working.Add( irp );
				AlterIRPRecursive( working, m_stateCalcCells, irps );
			}
			IRPCells = irps.ToArray();
			callback.Status( "\tSkew tiles matched to underlying tiling." );

			foreach( Cell irpCell in irps )
			{
				if( irpCell.IndexOfMaster == -1 )
				{
					Debug.Assert( false );
					callback.Status( "\tWarning! Unassigned IRP tile!" );
					irpCell.IndexOfMaster = 0;
				}

				Cell master = this.MasterCells[irpCell.IndexOfMaster];
				int irpSides = irpCell.Boundary.Segments.Count;
				int masterSides = master.Boundary.Segments.Count;
				if( irpSides != masterSides )
					throw new Exception( string.Format( "IRP had a cell with {0} sides, but the underlying hyperbolic tiling has cells with {1} sides.",
						irpSides, masterSides ) );
			}

			// NOTE: No slaves when we are 4D skew.
			if( this.HasValidIRPConfig )
			{
				AddIRPSlaves( info );
				callback.Status( "\tAdded slave tiles for IRP." );
			}

			// NOTE: We need to do this last because we've been altering the geometry above.
			foreach( Cell c in IRPCells )
			{
				if( c == null )
					continue;

				c.TextureVertices = TextureHelper.TextureCoords( c.Boundary, Geometry.Euclidean );

				// We need to subdivide pick info for 4D skew polyhedra.
				if( this.HasValidSkewConfig )
					foreach( PickInfo pi in c.PickInfo )
						pi.Subdivide();

				// We need to push this info into our IRP cells 
				// (it is used when determining twisting directions)
				c.Isometry = MasterCells[c.IndexOfMaster].Isometry;
			}
			callback.Status( "\tCalculated texture coordinates." );

			this.HasSkew = true;
		}

		private class IncidenceData
		{
			public IncidenceData( Cell c, int e, Cell i, int ie, bool r )
			{
				Cell = c;
				Edge = e;
				Incident = i;
				IncidentEdge = ie;
				Reflected = r;
			}
			public Cell Cell { get; set; }
			public int Edge { get; set; }

			public Cell Incident { get; set; }
			public int IncidentEdge { get; set; }
			public bool Reflected { get; set; }
		}

		private List<IncidenceData> GrabIncidenceData( Cell cell, List<Cell> allCells, bool poincare )
		{
			List<IncidenceData> result = new List<IncidenceData>();

			for( int e = 0; e < cell.Boundary.Segments.Count; e++ )
			{
				Segment seg = cell.Boundary.Segments[e];
				Vector3D mid = seg.Midpoint;

				foreach( Cell compare in allCells )
				{
					// The same? (or logically the same)
					// ZZZ - The latter check really isn't necessary.
					if( compare == cell || ( poincare && cell.IndexOfMaster == compare.IndexOfMaster ) )
						continue;

					for( int ie = 0; ie<compare.Boundary.Segments.Count; ie++ )
					{
						Segment segCompare = compare.Boundary.Segments[ie];
						if( segCompare.Midpoint == mid )
						{
							bool reflected = seg.P1 == segCompare.P1;	// ZZZ - may be problematic for non-orientable topologies (?)

							IncidenceData info = new IncidenceData( cell, e, compare, ie, reflected );
							result.Add( info );
							break;
						}
					}
				}
			}

			return result;
		}

		private void AlterIRPRecursive( List<Cell> working, List<Cell> stateCells, List<Cell> irps )
		{
			if( working.Count == 0 )
				return;

			// NOTE: the 'working' irps passed in should already be altered, and in it's final position!

			List<Cell> altered = new List<Cell>();

			foreach( Cell irp in working )
			{
				Cell master = this.MasterCells[irp.IndexOfMaster];

				// Grab incidence info.
				List<IncidenceData> masterIncidences = GrabIncidenceData( master, stateCells, poincare: true );
				List<IncidenceData> irpIncidences = GrabIncidenceData( irp, irps, poincare: false );
			
				// Try to update all the adjacent irp cells.
				foreach( IncidenceData irpIncidence in irpIncidences )
				{
					// Already done this one?
					Cell incidentIRP = irpIncidence.Incident;
					if( incidentIRP.IndexOfMaster != -1 )
						continue;

					// Find the corresponding master incidence data.
					IncidenceData masterIncidence = masterIncidences.Find( i => i.Edge == irpIncidence.Edge );
					if( masterIncidence == null )
					{
						// It should exist.
						Debug.Assert( false );
						continue;
					}

					List<Cell> test = irps.Where( c => c.IndexOfMaster == masterIncidence.Incident.IndexOfMaster ).ToList();
					if( test.Count > 0 )
					{
						// We don't want this to happen.
						Debug.Assert( false );
						continue;
					}

					// Reflect if needed.
					int incidentIRPEdge = irpIncidence.IncidentEdge;
					if( irpIncidence.Reflected ^ masterIncidence.Reflected )
					{
						incidentIRP.Boundary.Reverse();	// This mirrors about the 0th vertex.
						incidentIRPEdge = ( incidentIRP.Boundary.NumSides - 1 ) - incidentIRPEdge;
					}

					// Rotate if needed.
					int numRotates = incidentIRPEdge - masterIncidence.IncidentEdge;
					if( numRotates < 0 )
						numRotates += incidentIRP.Boundary.NumSides;
					incidentIRP.Boundary.Cycle( numRotates );

					// Set the cell index.
					incidentIRP.IndexOfMaster = masterIncidence.Incident.IndexOfMaster;

					CreatePickInfo( incidentIRP );

					altered.Add( incidentIRP );
				}
			}

			AlterIRPRecursive( altered, stateCells, irps );
		}

		private void CreatePickInfo( Cell irpCell )
		{
			if( irpCell.IndexOfMaster == -1 )
				throw new System.Exception( "wtf, yo?" );
			Cell master = this.MasterCells[irpCell.IndexOfMaster];

			Polygon boundary = irpCell.Boundary.Clone();
			List<PickInfo> pickData = new List<PickInfo>();

			SlicingCircles circles = this.Config.SlicingCircles;
			if( circles == null )
			{
				// Do nothing.	
			}
			else if( circles.FaceTwisting )
			{
				TwistData twistData = ClosestTwistingCircles( master.Boundary.Center );
				PickInfo info = new PickInfo( boundary, twistData );
				info.Color = Color.White;
				pickData.Add( info );
			}
			else if( circles.EdgeTwisting )
			{
				for( int s=0; s<boundary.NumSides; s++ )
				{
					TwistData twistData = ClosestTwistingCircles( master.Boundary.Segments[s].Midpoint );

					Segment seg = boundary.Segments[s];
					PickInfo info = new PickInfo(
						Polygon.FromPoints( new Vector3D[] { boundary.Center, seg.P1, seg.P2 } ),
						twistData );
					info.Color = Color.Blue;
					pickData.Add( info );
				}
			}
			else if( circles.VertexTwisting )
			{
				for( int s = 0; s < boundary.NumSides; s++ )
				{
					TwistData twistData = ClosestTwistingCircles( master.Boundary.Segments[s].P1 );

					Segment seg1 = boundary.Segments[s == 0 ? boundary.NumSides - 1 : s - 1];
					Segment seg2 = boundary.Segments[s];
					PickInfo info = new PickInfo(
						Polygon.FromPoints( new Vector3D[] { boundary.Center, seg1.Midpoint, seg2.P1, seg2.Midpoint } ),
						twistData );
					info.Color = Color.Red;
					pickData.Add( info );
				}
			}

			// ZZZ - We're not supporting puzzles with multiple types of twisting right now.
			/*
			Polygon boundary = irpCell.Boundary.Clone();
			boundary.Scale( 0.5 );
			 
			List<PickInfo> pickData = new List<PickInfo>();
			PickInfo info = new PickInfo( boundary, null );
			info.Color = Color.White;
			pickData.Add( info );
			
			for( int s=0; s<irpCell.Boundary.NumSides; s++ )
			{
				int idx1 = s == 0 ? irpCell.Boundary.NumSides - 1 : s - 1;
				int idx2 = s;

				Segment s1Outer = irpCell.Boundary.Segments[idx1];
				Segment s2Outer = irpCell.Boundary.Segments[idx2];
				Segment sInner = boundary.Segments[idx2];

				Vector3D[] p1Outer = s1Outer.Subdivide( 4 );
				Vector3D[] p2Outer = s2Outer.Subdivide( 4 );

				PickInfo edge = new PickInfo(
					Polygon.FromPoints( new Vector3D[] { sInner.P1, p2Outer[1], p2Outer[3], sInner.P2 } ),
					null );
				edge.Color = Color.Blue;

				PickInfo corner = new PickInfo(
					Polygon.FromPoints( new Vector3D[] { sInner.P1, p1Outer[3], p2Outer[0], p2Outer[1] } ),
					null );
				corner.Color = Color.Red;

				pickData.Add( edge );
				pickData.Add( corner );
			}
			 */

			irpCell.PickInfo = pickData.ToArray();
		}

		public struct Translation
		{
			public Translation( short x, short y, short z, Vector3D trans )
			{
				m_x = x;
				m_y = y;
				m_z = z;
				m_translation = trans;
			}
			public short m_x;
			public short m_y;
			public short m_z;
			public Vector3D m_translation;
		}

		private void AddIRPSlaves( VRMLInfo info )
		{
			double dx1 = info.DX.X;
			double dx2 = info.DX.Y;
			double dx3 = info.DX.Z;
			double dy1 = info.DY.X;
			double dy2 = info.DY.Y;
			double dy3 = info.DY.Z;
			double dz1 = info.DZ.X;
			double dz2 = info.DZ.Y;
			double dz3 = info.DZ.Z;

			int max = 31;
			int nx = max;
			int ny = max;
			int nz = max;

			List<Translation> translations = new List<Translation>();

			////////////////////////////////////////////////////////////////////////////////
			// This block taken as directly as possible from Vladamir's vec_viewer_proto.wrl

			var x0 = -((nx-1)*dx1 + (ny-1)*dx2 + (nz-1)*dx3) / 2; 
			var y0 = -((nx-1)*dy1 + (ny-1)*dy2 + (nz-1)*dy3) / 2;
			var z0 = -((nx-1)*dz1 + (ny-1)*dz2 + (nz-1)*dz3) / 2;

			var ix = 0;
			var iy = 0;
			var iz = 0;
			double x = 0;
			double y = 0;
			double z = 0;

			for( iz = 0; iz < nz; iz++){
				for( iy = 0; iy < ny; iy++){
					for( ix = 0; ix < nx; ix++){
						x = x0 + ix*dx1 + iy*dx2 + iz*dx3;
						y = y0 + ix*dy1 + iy*dy2 + iz*dy3;
						z = z0 + ix*dz1 + iy*dz2 + iz*dz3;
						translations.Add( 
							new Translation(
								(short)Math.Abs( ix - (max-1)/2 ), 
								(short)Math.Abs( iy - (max-1)/2 ), 
								(short)Math.Abs( iz - (max-1)/2 ),
								new Vector3D( x, y, z ) ) );
					}
				}
			}

			////////////////////////////////////////////////////////////////////////////////

			m_translations = translations.ToArray();
		}

		private void TraceGraph()
		{
			Trace.WriteLine( "START" );
			foreach( Cell master in this.MasterCells )
			{
				List<IncidenceData> masterIncidences = GrabIncidenceData( master, m_stateCalcCells, poincare: true );
				foreach( IncidenceData incident in masterIncidences )
				{
					Trace.WriteLine( string.Format( "master{0};master{1}", master.IndexOfMaster, incident.Incident.IndexOfMaster ) );
				}
			}
			Trace.WriteLine( "END" );
		}

		public bool IsSpherical
		{
			get
			{
				return this.Config.Geometry == Geometry.Spherical;
			}
		}

		/// <summary>
		/// For things that don't like NaN, +Inf, or extremely large values.
		/// </summary>
		public Vector3D InfinitySafe( Vector3D input )
		{
			if( !IsSpherical )
				return input;

			return Infinity.InfinitySafe( input );
		}

		/// <summary>
		/// Update the state based on a twist.
		/// </summary>
		public void UpdateState( SingleTwist twist )
		{
			UpdateState( Config, State, twist );
		}

		/// <summary>
		/// Check if puzzle is solved for both normal and toggling modes
		/// </summary>
		public bool IsSolved => (Config.IsToggling ? State.IsAllOn : State.IsSolved);

		/// <summary>
		/// Update the state based on a twist.
		/// </summary>
		/// <returns>A map of just the updated stickers (old sticker mapped to new)</returns>
		public static Dictionary<Sticker,Sticker> UpdateState( PuzzleConfig config, State state, SingleTwist twist )
		{
			// Maps from old sticker position to sticker hash.
			Dictionary<Vector3D, Sticker> oldMap = new Dictionary<Vector3D, Sticker>();

			// Maps from sticker to new sticker position.
			Dictionary<Sticker, Vector3D> newMap = new Dictionary<Sticker, Vector3D>();

			bool systolic = config.Systolic;
			IdentifiedTwistData identifiedTwistData = twist.IdentifiedTwistData;
			double rotation = systolic ? 1.0 : twist.Magnitude;
			if( !twist.LeftClick )
				rotation *= -1;

			bool isSpherical = config.Geometry == Geometry.Spherical;
			int count = 0;
			foreach( TwistData twistData in twist.StateCalcTD )
			{
				count++;
				Mobius mobius = twistData.MobiusForTwist( config, twist, rotation,
					count > identifiedTwistData.TwistDataForStateCalcs.Count );

				foreach( List<Sticker> list in twistData.AffectedStickersForSliceMask( twist.SliceMask ) )
				foreach( Sticker sticker in list )
				{
					// Old map
					Vector3D center = sticker.Poly.Center;
					if( isSpherical && Infinity.IsInfinite( center ) )
						center = Infinity.InfinityVector;
					oldMap[center] = sticker;

					// New map
					Vector3D transformed;
					if( isSpherical && Infinity.IsInfinite( center ) )
						transformed = mobius.ApplyToInfinite();
					else
						transformed = mobius.Apply( center );
					if( isSpherical && Infinity.IsInfinite( transformed ) )
						transformed = Infinity.InfinityVector;
					newMap[sticker] = transformed;
				}
			}

			Dictionary<Sticker, Sticker> updated = new Dictionary<Sticker, Sticker>();
			foreach( KeyValuePair<Sticker, Vector3D> kvp in newMap )
			{
				Sticker sticker2;
				if( !oldMap.TryGetValue( kvp.Value, out sticker2 ) )
				{
					// XXX - This currenty happens with moves on the boundary of the puzzle for p>=6,
					// and for points at infinity.
					//assert( false );
					continue;
				}
				
				Sticker sticker1 = kvp.Key;
				
				// Sticker has moved from sticker1 -> sticker2.
				state.SetStickerColorIndex( sticker2.CellIndex, sticker2.StickerIndex,
					state.GetStickerColorIndex( sticker1.CellIndex, sticker1.StickerIndex ) );

				if( sticker1.CellIndex == sticker2.CellIndex &&
					sticker1.StickerIndex == sticker2.StickerIndex )
					continue;
				updated[sticker1] = sticker2;
			}

			state.CommitChanges();
			return updated;
		}
	}
}
