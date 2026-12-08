namespace MagicTile
{
	using R3.Core;
	using R3.Geometry;
	using R3.Math;
	using System.Collections.Generic;
	using System.Linq;
	using Math = System.Math;

	/// <summary>
	/// An oriented hyperbolic geodesic, used as the axis of a geodesic twist.
	///
	/// We store two points on the axis: a center, and a "forward" point one step further along.
	/// Both transform naturally under isometries, and the pair defines the orientation.
	/// For Petrie-midpoint geodesics, the center is the midpoint of the step cutting a face corner,
	/// and the forward point is the midpoint of the next such step, so it is itself a twist center.
	///
	/// Signed distances are positive on the left of the axis (looking along its direction).
	/// In the annulus picture (the quotient by the twist translation), the left side is the inner side,
	/// and a positive translation is a CCW rotation of the annulus.
	///
	/// This class is immutable (and so safe to share across threads during puzzle building).
	/// </summary>
	public class GeodesicAxis
	{
		public GeodesicAxis( Vector3D center, Vector3D forward )
		{
			Center = center;
			Forward = forward;

			m_toFrame = new Mobius();
			m_toFrame.Isometry( Geometry.Hyperbolic, 0, -center );
			m_fromFrame = m_toFrame.Inverse();

			Vector3D f = m_toFrame.Apply( forward );
			Step = DonHatch.e2hNorm( f.Abs() );
			f.Normalize();
			m_dir = f;
		}

		/// <summary>
		/// A point on the axis (the twist center).
		/// </summary>
		public Vector3D Center { get; private set; }

		/// <summary>
		/// A point further along the axis, defining the orientation.
		/// </summary>
		public Vector3D Forward { get; private set; }

		/// <summary>
		/// The hyperbolic distance from Center to Forward.
		/// </summary>
		public double Step { get; private set; }

		// A Mobius taking Center to the origin, and its inverse.
		// In that frame, the axis is a diameter with unit direction m_dir.
		private Mobius m_toFrame, m_fromFrame;
		private Vector3D m_dir;

		public GeodesicAxis Transformed( Mobius m )
		{
			return new GeodesicAxis( m.Apply( Center ), m.Apply( Forward ) );
		}

		public GeodesicAxis Transformed( Isometry i )
		{
			return new GeodesicAxis( i.Apply( Center ), i.Apply( Forward ) );
		}

		/// <summary>
		/// The same axis, with the opposite orientation.
		/// </summary>
		public GeodesicAxis Flipped()
		{
			return new GeodesicAxis( Center, PointAt( -Step, 0 ) );
		}

		/// <summary>
		/// Signed hyperbolic distance from p to the axis, positive on the left.
		/// </summary>
		public double SignedDistance( Vector3D p )
		{
			Vector3D x = m_toFrame.Apply( p );
			double cross = m_dir.X * x.Y - m_dir.Y * x.X;
			double denom = 1 - x.MagSquared();
			if( denom <= 0 )
				return cross > 0 ? double.PositiveInfinity : double.NegativeInfinity;
			return DonHatch.asinh( 2 * cross / denom );
		}

		/// <summary>
		/// The average signed distance of some points to the axis.
		/// For a polygon lying between two curves at constant distance from the axis, the average over its vertices does too.
		/// </summary>
		public double SignedDistance( IEnumerable<Vector3D> points )
		{
			double sum = 0;
			int count = 0;
			foreach( Vector3D p in points )
			{
				if( Infinity.IsInfinite( p ) || p.Abs() >= 1 )
					continue;
				sum += SignedDistance( p );
				count++;
			}
			return count == 0 ? 0 : sum / count;
		}

		/// <summary>
		/// If p is on the axis (and not too close to the disk boundary), its signed position along the axis from the center.
		/// Otherwise null.
		/// </summary>
		public double? AlongPosition( Vector3D p )
		{
			if( p.Abs() > 0.999 || !Tolerance.Zero( SignedDistance( p ), 1e-6 ) )
				return null;
			Vector3D x = m_toFrame.Apply( p );
			double s = DonHatch.e2hNorm( x.Abs() );
			return x.Dot( m_dir ) < 0 ? -s : s;
		}

		/// <summary>
		/// Whether this axis lies on the same full geodesic as another (in either orientation).
		/// </summary>
		public bool SameGeodesic( GeodesicAxis other )
		{
			return
				Tolerance.Zero( SignedDistance( other.Center ) ) &&
				Tolerance.Zero( SignedDistance( other.Forward ) );
		}

		/// <summary>
		/// Whether another axis on the same geodesic is oriented the same way as us.
		/// </summary>
		public bool SameOrientation( GeodesicAxis other )
		{
			Vector3D x = m_toFrame.Apply( other.Forward ) - m_toFrame.Apply( other.Center );
			return x.Dot( m_dir ) > 0;
		}

		/// <summary>
		/// Returns the point reached by moving 'along' along the axis from the center,
		/// then 'perp' perpendicular to the axis (positive to the left).
		/// </summary>
		public Vector3D PointAt( double along, double perp )
		{
			// Along the axis first (in our frame this is along a diameter).
			Vector3D p = m_dir * DonHatch.h2eNorm( Math.Abs( along ) );
			if( along < 0 )
				p *= -1;

			if( perp != 0 )
			{
				// Then move perpendicular, by translating the origin to p.
				Vector3D left = new Vector3D( -m_dir.Y, m_dir.X );
				Vector3D q = left * DonHatch.h2eNorm( Math.Abs( perp ) );
				if( perp < 0 )
					q *= -1;
				Mobius m = new Mobius();
				m.Isometry( Geometry.Hyperbolic, 0, p );
				p = m.Apply( q );
			}

			return m_fromFrame.Apply( p );
		}

		/// <summary>
		/// The ideal endpoints of the axis, in the order of its orientation (back, front).
		/// </summary>
		public void IdealPoints( out Vector3D back, out Vector3D front )
		{
			back = m_fromFrame.Apply( -m_dir );
			front = m_fromFrame.Apply( m_dir );
			back.Normalize();
			front.Normalize();
		}

		/// <summary>
		/// The geodesic itself, as a circle (or line).
		/// </summary>
		public Circle Geodesic()
		{
			return Hypercycle( 0 );
		}

		/// <summary>
		/// The curve at constant signed distance 'offset' from the axis.
		/// </summary>
		public Circle Hypercycle( double offset )
		{
			Vector3D back, front;
			IdealPoints( out back, out front );
			Vector3D mid = PointAt( 0, offset );
			return new Circle( back, mid, front );
		}

		/// <summary>
		/// A Mobius translating along the axis by the hyperbolic distance 'dist' (positive is forward).
		/// </summary>
		public Mobius Translation( double dist )
		{
			if( Tolerance.Zero( dist ) )
				return Mobius.Identity();

			Mobius m = new Mobius();
			m.Geodesic( Geometry.Hyperbolic, Center, PointAt( dist, 0 ) );
			return m;
		}
	}

	/// <summary>
	/// A cut used by geodesic twists: the hypercycle at a signed offset from an axis.
	/// We remember the axis, so we know exactly which side of the cut a point is on.
	/// </summary>
	public class GeodesicCut : CircleNE
	{
		public GeodesicCut( GeodesicAxis axis, double offset )
		{
			Init( axis, offset );
		}

		private void Init( GeodesicAxis axis, double offset )
		{
			Axis = axis;
			Offset = offset;

			Circle c = axis.Hypercycle( offset );
			Center = c.Center;
			Radius = c.Radius;
			P1 = c.P1;
			P2 = c.P2;

			// The NE center should be off the cut. Any point on a fixed side will do.
			CenterNE = axis.PointAt( 0, offset - 1 );
		}

		public GeodesicAxis Axis { get; private set; }

		/// <summary>
		/// Signed offset from the axis (positive is left).
		/// </summary>
		public double Offset { get; private set; }

		/// <summary>
		/// Signed distance from a point to this cut, positive on the left.
		/// </summary>
		public double SignedDistance( Vector3D p )
		{
			return Axis.SignedDistance( p ) - Offset;
		}

		public new GeodesicCut Clone()
		{
			return (GeodesicCut)MemberwiseClone();
		}

		// NOTE: Our axis is immutable, so a shallow clone followed by a transform is safe
		//		 (we replace the axis rather than editing it).
		public override void Transform( Mobius m )
		{
			Init( Axis.Transformed( m ), Offset );
		}

		public override void Transform( Isometry i )
		{
			// A reflection keeps the direction of the axis, but swaps its left and right sides.
			Init( Axis.Transformed( i ), i.Reflected ? -Offset : Offset );
		}

		public override void Reflect( Circle c )
		{
			throw new System.NotImplementedException( "Geodesic cuts don't support reflection." );
		}

		public override void Reflect( Segment s )
		{
			throw new System.NotImplementedException( "Geodesic cuts don't support reflection." );
		}
	}
}
