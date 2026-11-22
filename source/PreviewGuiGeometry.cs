using UnityEngine;

namespace ClothingFitPreview
{
    internal static class CanvasPreviewGeometry
    {
        internal static Vector2 ToUv(Vector2 pointer, Rect image)
        {
            return new Vector2((pointer.x - image.x) / image.width, (image.yMax - pointer.y) / image.height);
        }

        internal static bool ClipLine(Rect bounds, ref Vector2 a, ref Vector2 b)
        {
            Vector2 start, end;
            if (!TexturePaintUvGuideMath.ClipLine(a, b, bounds, out start, out end)) return false;
            a = start;
            b = end;
            return true;
        }

        internal static Vector2 EllipsePoint(Vector2 center, Vector2 radii, float rotationRadians, float angleRadians)
        {
            float x = radii.x * Mathf.Cos(angleRadians), y = radii.y * Mathf.Sin(angleRadians);
            float cos = Mathf.Cos(rotationRadians), sin = Mathf.Sin(rotationRadians);
            return center + new Vector2(x * cos - y * sin, x * sin + y * cos);
        }
    }

    internal static class PreviewGuiGeometry
    {
        internal static void Rotate(float degrees, Vector2 pivot)
        {
            if (degrees == 0f) return;
            Matrix4x4 prior = GUI.matrix;
            if (prior == Matrix4x4.identity)
            {
                GUIUtility.RotateAroundPivot(degrees, pivot);
                return;
            }
            Vector2 rootPivot;
            try
            {
                GUI.matrix = Matrix4x4.identity;
                rootPivot = GUIUtility.GUIToScreenPoint(pivot);
            }
            finally { GUI.matrix = prior; }
            // Unity 5.6 RotateAroundPivot applies an unscaled pivot after the
            // window transform. Rotate in layout space first instead.
            GUI.matrix = RotateInLayout(prior, rootPivot, degrees);
        }

        internal static Matrix4x4 RotateInLayout(Matrix4x4 prior, Vector2 pivot, float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(radians), sin = Mathf.Sin(radians);
            Matrix4x4 rotate = Matrix4x4.identity;
            rotate.m00 = cos;
            rotate.m01 = -sin;
            rotate.m10 = sin;
            rotate.m11 = cos;
            rotate.m03 = pivot.x - cos * pivot.x + sin * pivot.y;
            rotate.m13 = pivot.y - sin * pivot.x - cos * pivot.y;
            return prior * rotate;
        }
    }
}
