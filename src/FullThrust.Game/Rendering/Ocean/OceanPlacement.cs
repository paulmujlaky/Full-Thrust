using Brutal.Numerics;
using FullThrust.Game.Terrain;

namespace FullThrust.Game.Rendering.Ocean;

// The nearest sea this frame: a plane frame about an anchor on its surface under the camera, in which waves, bathymetry and surf are laid out.
public struct OceanPlacement {

    public TerrainRenderer.BodyTerrain Body;

    // Sea level, the body's reference radius.
    public double Radius;

    // Body-fixed anchor on the sea surface and the east and north it is laid out along.
    public double3 Anchor;
    public double3 East;
    public double3 North;

    // Plane coordinates about the anchor, in metres, of the floating origin and of the camera.
    public double2 OriginPlane;
    public double2 CameraPlane;

    // Camera height above the sea surface in metres.
    public double CameraAltitude;

    // East and north at the anchor and the camera's vertical, in render-local axes.
    public double3 EastWorld;
    public double3 NorthWorld;
    public double3 UpWorld;

    // The trench dug below sea level that is nearest the camera: the ends of its middle line on the sea, from the floating origin, and metres either side; 0 for none.
    public float4 PitFrom;
    public float3 PitTo;

    // Turns body-fixed directions into render-local ones.
    public doubleQuat Rotation;

}
