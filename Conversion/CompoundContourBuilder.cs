using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace TextToShape.Conversion;

/// <summary>
/// 1文字（または1グリフ）内の複数輪郭を「外輪郭＋内包される穴」のグループに分類し、
/// 穴を外輪郭へブリッジ接続して 1 つの閉じた線パスに統合するビルダー。
/// </summary>
internal static class CompoundContourBuilder
{
    public static IReadOnlyList<IReadOnlyList<LineShapePointModel>> BuildShapeContours(IReadOnlyList<GlyphContour> contours)
    {
        if (contours.Count == 0)
        {
            return Array.Empty<IReadOnlyList<LineShapePointModel>>();
        }

        var entries = contours
            .Where(c => c.Points.Count >= 3)
            .Select(c => new ContourEntry(
                c.Points,
                FlattenContour(c.Points),
                CalculateSignedArea(c.Points)))
            .Where(e => Math.Abs(e.SignedArea) > 1e-3 && e.Polygon.Count >= 3)
            .OrderByDescending(e => Math.Abs(e.SignedArea))
            .ToList();

        if (entries.Count == 0)
        {
            return Array.Empty<IReadOnlyList<LineShapePointModel>>();
        }

        // 各輪郭の直接の親とネスト深さ（偶数: 外輪郭, 奇数: 穴）を判定する
        var parentIndices = new int[entries.Count];
        var depths = new int[entries.Count];

        for (int i = 0; i < entries.Count; i++)
        {
            int parent = -1;
            int depth = 0;
            Point testPoint = entries[i].Polygon[0];

            // 面積降順なので j < i の範囲にのみ親候補が存在する
            for (int j = i - 1; j >= 0; j--)
            {
                if (IsPointInsidePolygon(testPoint, entries[j].Polygon))
                {
                    if (parent == -1)
                    {
                        parent = j;
                    }
                    depth++;
                }
            }

            parentIndices[i] = parent;
            depths[i] = depth;
        }

        var groups = new Dictionary<int, List<LineShapePointModel>>();
        var resultOrder = new List<int>();

        for (int i = 0; i < entries.Count; i++)
        {
            if (depths[i] % 2 == 0)
            {
                // 外輪郭
                var outer = EnsureClockwise(entries[i].Points).ToList();
                groups[i] = outer;
                resultOrder.Add(i);
            }
            else
            {
                // 穴（直近の親である外輪郭にマージする）
                int parentIdx = parentIndices[i];
                if (parentIdx >= 0 && groups.TryGetValue(parentIdx, out var parentList))
                {
                    var hole = EnsureCounterClockwise(entries[i].Points);
                    MergeContourWithBridge(parentList, hole);
                }
            }
        }

        return resultOrder.Select(idx => (IReadOnlyList<LineShapePointModel>)groups[idx]).ToList();
    }

    private static void MergeContourWithBridge(List<LineShapePointModel> combined, IReadOnlyList<LineShapePointModel> contour)
    {
        var (combinedIndex, contourIndex) = FindClosestPair(combined, contour);
        var bridgePoint = combined[combinedIndex] with
        {
            IncomingControl = null,
            OutgoingControl = null,
        };
        var cycledContour = Cycle(contour, contourIndex);

        var insertion = new List<LineShapePointModel>(cycledContour.Count + 2)
        {
            ClearControls(cycledContour[0]),
        };
        insertion.AddRange(cycledContour.Skip(1));
        insertion.Add(ClearControls(cycledContour[0]));
        insertion.Add(bridgePoint);

        combined.InsertRange(combinedIndex + 1, insertion);
    }

    private static (int CombinedIndex, int ContourIndex) FindClosestPair(
        IReadOnlyList<LineShapePointModel> combined,
        IReadOnlyList<LineShapePointModel> contour)
    {
        int bestCombinedIndex = 0;
        int bestContourIndex = 0;
        double bestDistance = double.MaxValue;

        for (int i = 0; i < combined.Count; i++)
        {
            for (int j = 0; j < contour.Count; j++)
            {
                double distSq = (combined[i].Anchor - contour[j].Anchor).LengthSquared;
                if (distSq < bestDistance)
                {
                    bestDistance = distSq;
                    bestCombinedIndex = i;
                    bestContourIndex = j;
                }
            }
        }

        return (bestCombinedIndex, bestContourIndex);
    }

    private static IReadOnlyList<LineShapePointModel> Cycle(IReadOnlyList<LineShapePointModel> points, int startIndex)
    {
        if (startIndex == 0)
        {
            return points;
        }
        return points.Skip(startIndex).Concat(points.Take(startIndex)).ToArray();
    }

    private static LineShapePointModel ClearControls(LineShapePointModel point)
    {
        return point with { IncomingControl = null, OutgoingControl = null };
    }

    private static IReadOnlyList<LineShapePointModel> EnsureClockwise(IReadOnlyList<LineShapePointModel> points)
    {
        return CalculateSignedArea(points) > 0 ? ReverseContour(points) : points;
    }

    private static IReadOnlyList<LineShapePointModel> EnsureCounterClockwise(IReadOnlyList<LineShapePointModel> points)
    {
        return CalculateSignedArea(points) < 0 ? ReverseContour(points) : points;
    }

    private static IReadOnlyList<LineShapePointModel> ReverseContour(IReadOnlyList<LineShapePointModel> points)
    {
        var reversed = new List<LineShapePointModel>(points.Count);
        for (int i = points.Count - 1; i >= 0; i--)
        {
            reversed.Add(new LineShapePointModel(
                points[i].Anchor,
                IncomingControl: points[i].OutgoingControl,
                OutgoingControl: points[i].IncomingControl));
        }
        return reversed;
    }

    private static double CalculateSignedArea(IReadOnlyList<LineShapePointModel> points)
    {
        var poly = FlattenContour(points, segmentsPerBezier: 4);
        double area = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            Point a = poly[i];
            Point b = poly[(i + 1) % poly.Count];
            area += (a.X * b.Y) - (b.X * a.Y);
        }
        return area * 0.5;
    }

    private static List<Point> FlattenContour(IReadOnlyList<LineShapePointModel> points, int segmentsPerBezier = 6)
    {
        var poly = new List<Point>(points.Count * 2);
        for (int i = 0; i < points.Count; i++)
        {
            LineShapePointModel current = points[i];
            LineShapePointModel next = points[(i + 1) % points.Count];
            poly.Add(current.Anchor);

            if (current.OutgoingControl.HasValue || next.IncomingControl.HasValue)
            {
                Point p0 = current.Anchor;
                Point p1 = current.OutgoingControl ?? current.Anchor;
                Point p2 = next.IncomingControl ?? next.Anchor;
                Point p3 = next.Anchor;

                for (int s = 1; s < segmentsPerBezier; s++)
                {
                    double t = (double)s / segmentsPerBezier;
                    double u = 1.0 - t;
                    double x = (u * u * u * p0.X) + (3 * u * u * t * p1.X) + (3 * u * t * t * p2.X) + (t * t * t * p3.X);
                    double y = (u * u * u * p0.Y) + (3 * u * u * t * p1.Y) + (3 * u * t * t * p2.Y) + (t * t * t * p3.Y);
                    poly.Add(new Point(x, y));
                }
            }
        }
        return poly;
    }

    private static bool IsPointInsidePolygon(Point pt, IReadOnlyList<Point> polygon)
    {
        bool inside = false;
        int count = polygon.Count;
        for (int i = 0, j = count - 1; i < count; j = i++)
        {
            Point pi = polygon[i];
            Point pj = polygon[j];

            if (((pi.Y > pt.Y) != (pj.Y > pt.Y)) &&
                (pt.X < (pj.X - pi.X) * (pt.Y - pi.Y) / (pj.Y - pi.Y) + pi.X))
            {
                inside = !inside;
            }
        }
        return inside;
    }

    private sealed record ContourEntry(
        IReadOnlyList<LineShapePointModel> Points,
        List<Point> Polygon,
        double SignedArea);
}
