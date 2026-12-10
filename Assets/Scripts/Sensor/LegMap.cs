using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Turns a point in the webcam picture into a point in the room. One camera cannot measure distance, so the leg is
/// assumed to stay in one upright plane (the leg's side plane). That plane and the picture-to-plane mapping (a
/// homography) are fitted from matching points: where the controller touched, and where the camera saw that joint.
/// It holds only while the camera stays still and the leg stays in that plane.
/// </summary>
public class LegMap
{
    Vector3 origin, along; // the plane: through origin, spanned by along (level) and up
    Vector2 imageCentre, planeCentre;
    float imageScale, planeScale;
    double[] h;            // 3 x 3 homography with the last entry fixed at 1, on centred and scaled coordinates

    /// <summary>Level direction at right angles to the leg's plane.</summary>
    public Vector3 Normal => Vector3.Cross(along, Vector3.up).normalized;

    /// <summary>Typical distance between the touched points and where the fitted map puts them, metres.</summary>
    public float FitError { get; private set; }
    /// <summary>Typical distance of the touched points from the fitted upright plane, metres.</summary>
    public float PlaneError { get; private set; }

    /// <param name="image">Where the camera saw each point, as fractions of the picture.</param>
    /// <param name="room">Where the controller was for each point, metres, y up. At least 4, not all on one line.</param>
    public static LegMap TryCreate(IReadOnlyList<Vector2> image, IReadOnlyList<Vector3> room)
    {
        int n = image.Count;
        if (n < 4 || room.Count != n) return null;
        var map = new LegMap();

        // The upright plane that passes closest to the points: its level direction is the main spread seen from above.
        Vector3 centre = Vector3.zero;
        foreach (var p in room) centre += p / n;
        float xx = 0f, xz = 0f, zz = 0f;
        foreach (var p in room)
        {
            Vector3 d = p - centre;
            xx += d.x * d.x;
            xz += d.x * d.z;
            zz += d.z * d.z;
        }
        float heading = 0.5f * Mathf.Atan2(2f * xz, xx - zz);
        map.origin = centre;
        map.along = new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading));

        var plane = new Vector2[n];
        float offPlane = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = room[i] - centre;
            plane[i] = new Vector2(Vector3.Dot(d, map.along), d.y);
            float away = Vector3.Dot(d, map.Normal);
            offPlane += away * away;
        }
        map.PlaneError = Mathf.Sqrt(offPlane / n);

        Normalise(image, out map.imageCentre, out map.imageScale);
        Normalise(plane, out map.planeCentre, out map.planeScale);
        if (map.imageScale < 1e-4f || map.planeScale < 1e-4f) return null;

        // Least squares on the two linear equations each point gives for the eight unknowns.
        var normal = new double[8, 9];
        for (int i = 0; i < n; i++)
        {
            Vector2 a = (image[i] - map.imageCentre) / map.imageScale;
            Vector2 b = (plane[i] - map.planeCentre) / map.planeScale;
            Accumulate(normal, new double[] { a.x, a.y, 1, 0, 0, 0, -b.x * a.x, -b.x * a.y }, b.x);
            Accumulate(normal, new double[] { 0, 0, 0, a.x, a.y, 1, -b.y * a.x, -b.y * a.y }, b.y);
        }
        map.h = Solve(normal);
        if (map.h == null) return null;

        float error = 0f;
        for (int i = 0; i < n; i++)
        {
            if (!map.TryMap(image[i], out var mapped)) return null;
            Vector3 expected = map.origin + map.along * plane[i].x + Vector3.up * plane[i].y;
            error += (mapped - expected).sqrMagnitude;
        }
        map.FitError = Mathf.Sqrt(error / n);
        return map;
    }

    /// <summary>The point in the room for a point in the picture; false when it falls beyond the plane's horizon.</summary>
    public bool TryMap(Vector2 imagePoint, out Vector3 room)
    {
        Vector2 a = (imagePoint - imageCentre) / imageScale;
        double w = h[6] * a.x + h[7] * a.y + 1.0;
        room = default;
        if (w < 0.05) return false; // 1 at the middle of the calibration points
        var b = new Vector2((float)((h[0] * a.x + h[1] * a.y + h[2]) / w), (float)((h[3] * a.x + h[4] * a.y + h[5]) / w));
        Vector2 p = b * planeScale + planeCentre;
        room = origin + along * p.x + Vector3.up * p.y;
        return true;
    }

    static void Normalise(IReadOnlyList<Vector2> points, out Vector2 centre, out float scale)
    {
        centre = Vector2.zero;
        foreach (var p in points) centre += p / points.Count;
        scale = 0f;
        foreach (var p in points) scale += Vector2.Distance(p, centre) / points.Count;
    }

    static void Accumulate(double[,] normal, double[] row, double value)
    {
        for (int r = 0; r < 8; r++)
        {
            for (int c = 0; c < 8; c++) normal[r, c] += row[r] * row[c];
            normal[r, 8] += row[r] * value;
        }
    }

    // Gaussian elimination with partial pivoting; null when the points do not pin the map down (all on one line).
    static double[] Solve(double[,] m)
    {
        for (int column = 0; column < 8; column++)
        {
            int pivot = column;
            for (int r = column + 1; r < 8; r++)
                if (System.Math.Abs(m[r, column]) > System.Math.Abs(m[pivot, column])) pivot = r;
            if (System.Math.Abs(m[pivot, column]) < 1e-6) return null;
            for (int c = 0; c < 9; c++) (m[column, c], m[pivot, c]) = (m[pivot, c], m[column, c]);
            for (int r = 0; r < 8; r++)
            {
                if (r == column) continue;
                double factor = m[r, column] / m[column, column];
                for (int c = column; c < 9; c++) m[r, c] -= factor * m[column, c];
            }
        }
        var x = new double[8];
        for (int i = 0; i < 8; i++) x[i] = m[i, 8] / m[i, i];
        return x;
    }
}
