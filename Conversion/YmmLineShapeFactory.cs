using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin.Brush;
using YukkuriMovieMaker.Plugin.Shape;
using YukkuriMovieMaker.Project.Items;

namespace TextToShape.Conversion;

/// <summary>
/// テキストの輪郭点列から YMM4 の図形アイテム「線」(<see cref="ShapeItem"/>) を生成するファクトリ。
/// </summary>
internal static class YmmLineShapeFactory
{
    private const double HandleTolerance = 0.001;
    private const double CornerDotThreshold = -0.98;
    private const double FullLengthRate = 100.0;

    private static readonly Assembly YmmAssembly = typeof(ShapeItem).Assembly;
    private static readonly Type LineShapePluginType = GetYmmType("YukkuriMovieMaker.Shape.LineShapePlugin");
    private static readonly Type LineShapeParameterType = GetYmmType("YukkuriMovieMaker.Shape.LineShapeParameter");
    private static readonly Type LineTypeEnum = GetYmmType("YukkuriMovieMaker.Shape.LineType");
    private static readonly Type LineShapeCapStyleEnum = GetYmmType("YukkuriMovieMaker.Shape.LineShapeCapStyle");
    private static readonly Type LineShapeLineJoinEnum = GetYmmType("YukkuriMovieMaker.Shape.LineShapeLineJoin");
    private static readonly Type LineShapePointType = GetYmmType("YukkuriMovieMaker.Shape.LineShapePoint");
    private static readonly Type CubicBezierLineShapePointType = GetYmmType("YukkuriMovieMaker.Shape.CubicBezierLineShapePoint");
    private static readonly Type SolidColorBrushPluginType = GetYmmType("YukkuriMovieMaker.Plugin.Brush.SolidColorBrushPlugin");

    public static ShapeItem? CreateLineShapeItem(
        IReadOnlyList<LineShapePointModel> points,
        TextItem sourceText,
        int localFrame,
        int fps,
        int layerOffset)
    {
        if (points.Count < 3)
        {
            return null;
        }

        // バウンディングボックス中心をローカル原点 (0, 0) にする
        (double centerX, double centerY) = CalculateBoundsCenter(points);
        var localPoints = points
            .Select(p => new LineShapePointModel(
                new Point(p.Anchor.X - centerX, p.Anchor.Y - centerY),
                p.IncomingControl.HasValue ? new Point(p.IncomingControl.Value.X - centerX, p.IncomingControl.Value.Y - centerY) : null,
                p.OutgoingControl.HasValue ? new Point(p.OutgoingControl.Value.X - centerX, p.OutgoingControl.Value.Y - centerY) : null))
            .ToArray();

        IShapeParameter parameter = CreateLineParameter(localPoints, sourceText, localFrame, fps);

        double baseX = sourceText.X.GetValue(localFrame, sourceText.Length, fps);
        double baseY = sourceText.Y.GetValue(localFrame, sourceText.Length, fps);
        double baseZ = sourceText.Z.GetValue(localFrame, sourceText.Length, fps);
        double zoom = sourceText.Zoom.GetValue(localFrame, sourceText.Length, fps);
        double rotation = sourceText.Rotation.GetValue(localFrame, sourceText.Length, fps);
        double opacity = sourceText.Opacity.GetValue(localFrame, sourceText.Length, fps);

        double scale = zoom / 100.0;
        double rad = rotation * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double worldX = baseX + ((centerX * cos - centerY * sin) * scale);
        double worldY = baseY + ((centerX * sin + centerY * cos) * scale);

        var item = new ShapeItem
        {
            Frame = sourceText.Frame,
            Layer = layerOffset,
            Length = sourceText.Length,
            Group = 0,
            Blend = sourceText.Blend,
            IsInverted = sourceText.IsInverted,
            IsAlwaysOnTop = sourceText.IsAlwaysOnTop,
            IsClippingWithObjectAbove = sourceText.IsClippingWithObjectAbove,
            FadeIn = sourceText.FadeIn,
            FadeOut = sourceText.FadeOut,
            ShapeType2 = LineShapePluginType,
            ShapeParameter = parameter,
        };

        item.X.CopyFrom(new Animation(worldX));
        item.Y.CopyFrom(new Animation(worldY));
        item.Z.CopyFrom(new Animation(baseZ));
        item.Zoom.CopyFrom(new Animation(zoom));
        item.Rotation.CopyFrom(new Animation(rotation));
        item.Opacity.CopyFrom(new Animation(opacity));

        return item;
    }

    private static IShapeParameter CreateLineParameter(
        IReadOnlyList<LineShapePointModel> localPoints,
        TextItem sourceText,
        int localFrame,
        int fps)
    {
        object parameter = Activator.CreateInstance(
            LineShapeParameterType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: null,
            culture: null)
            ?? throw new InvalidOperationException("LineShapeParameter could not be created.");

        bool useCubicBezier = localPoints.Any(p => p.HasBezierControl);
        string lineType = useCubicBezier ? "CubicBezier" : "Straight";

        SetProperty(parameter, "LineType", Enum.Parse(LineTypeEnum, lineType));
        SetProperty(parameter, "IsClosed", true);
        SetProperty(parameter, "Points", CreateImmutablePointList(localPoints, useCubicBezier));
        SetProperty(parameter, "StartCap", Enum.Parse(LineShapeCapStyleEnum, "Flat"));
        SetProperty(parameter, "EndCap", Enum.Parse(LineShapeCapStyleEnum, "Flat"));
        SetProperty(parameter, "LineJoin", Enum.Parse(LineShapeLineJoinEnum, "Round"));

        CopyAnimation(parameter, "LengthRate", FullLengthRate);

        double fontSize = Math.Max(1.0, sourceText.FontSize.GetValue(localFrame, sourceText.Length, fps));
        double strokeThickness = IsBorderStyle(sourceText.Style)
            ? Math.Max(1.0, fontSize * 0.08)
            : 0.0;
        CopyAnimation(parameter, "Thickness", strokeThickness);

        ApplySolidColorBrush(parameter, "FillBrush", sourceText.FontColor);
        ApplySolidColorBrush(parameter, "Brush", IsBorderStyle(sourceText.Style) ? sourceText.StyleColor : Colors.Transparent);

        return (IShapeParameter)parameter;
    }

    private static bool IsBorderStyle(YukkuriMovieMaker.Project.Items.Style style)
    {
        return style is YukkuriMovieMaker.Project.Items.Style.Border
            or YukkuriMovieMaker.Project.Items.Style.BorderLight
            or YukkuriMovieMaker.Project.Items.Style.SharpBorder
            or YukkuriMovieMaker.Project.Items.Style.SharpBorderLight;
    }

    private static void ApplySolidColorBrush(object parameter, string propertyName, Color color)
    {
        object? brushObj = parameter.GetType().GetProperty(propertyName)?.GetValue(parameter);
        if (brushObj is not YukkuriMovieMaker.Plugin.Brush.Brush ymmBrush)
        {
            return;
        }

        ymmBrush.Type = SolidColorBrushPluginType;
        ymmBrush.Parameter = new SolidColorBrushParameter
        {
            Color = color
        };
    }

    private static object CreateImmutablePointList(IReadOnlyList<LineShapePointModel> localPoints, bool useCubicBezier)
    {
        IReadOnlyList<LineShapePointModel> points = useCubicBezier ? ExpandSharpBezierCorners(localPoints) : localPoints;
        Array pointsArray = Array.CreateInstance(LineShapePointType, points.Count);

        for (int i = 0; i < points.Count; i++)
        {
            object linePoint = useCubicBezier
                ? CreateCubicBezierPoint(points[i])
                : CreateStraightPoint(points[i].Anchor);
            pointsArray.SetValue(linePoint, i);
        }

        MethodInfo createRangeMethod = typeof(ImmutableList)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m =>
                m.Name == "CreateRange" &&
                m.IsGenericMethodDefinition &&
                m.GetParameters().Length == 1)
            .MakeGenericMethod(LineShapePointType);

        return createRangeMethod.Invoke(null, new object[] { pointsArray })
            ?? throw new InvalidOperationException("ImmutableList<LineShapePoint> could not be created.");
    }

    private static IReadOnlyList<LineShapePointModel> ExpandSharpBezierCorners(IReadOnlyList<LineShapePointModel> points)
    {
        var result = new List<LineShapePointModel>(points.Count);
        foreach (LineShapePointModel point in points)
        {
            if (!HasIndependentHandles(point))
            {
                result.Add(point);
                continue;
            }

            // YMM4 の CubicBezierLineShapePoint は入出力ハンドルで1つの角度を共有するため、
            // 鋭角コーナーは同一点2つに分割してハンドル方向を独立させる。
            result.Add(point with { OutgoingControl = null });
            result.Add(point with { IncomingControl = null });
        }
        return result;
    }

    private static bool HasIndependentHandles(LineShapePointModel point)
    {
        if (!point.IncomingControl.HasValue || !point.OutgoingControl.HasValue)
        {
            return false;
        }

        Vector incoming = point.IncomingControl.Value - point.Anchor;
        Vector outgoing = point.OutgoingControl.Value - point.Anchor;
        if (incoming.Length < HandleTolerance || outgoing.Length < HandleTolerance)
        {
            return false;
        }

        incoming.Normalize();
        outgoing.Normalize();
        return Vector.Multiply(incoming, outgoing) > CornerDotThreshold;
    }

    private static object CreateStraightPoint(Point point)
    {
        return Activator.CreateInstance(LineShapePointType, point.X, point.Y)
            ?? throw new InvalidOperationException("LineShapePoint could not be created.");
    }

    private static object CreateCubicBezierPoint(LineShapePointModel point)
    {
        object basePoint = CreateStraightPoint(point.Anchor);
        Vector outgoing = point.OutgoingControl.HasValue ? point.OutgoingControl.Value - point.Anchor : new Vector();
        Vector incoming = point.IncomingControl.HasValue ? point.IncomingControl.Value - point.Anchor : new Vector();
        bool hasOutgoing = outgoing.Length > HandleTolerance;
        bool hasIncoming = incoming.Length > HandleTolerance;
        double angle = CalculateSharedHandleAngle(outgoing, incoming, hasOutgoing, hasIncoming);

        return Activator.CreateInstance(
            CubicBezierLineShapePointType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: new object[]
            {
                basePoint,
                angle,
                hasIncoming ? incoming.Length : 0.0,
                hasOutgoing ? outgoing.Length : 0.0,
            },
            culture: null)
            ?? throw new InvalidOperationException("CubicBezierLineShapePoint could not be created.");
    }

    private static double CalculateSharedHandleAngle(Vector outgoing, Vector incoming, bool hasOutgoing, bool hasIncoming)
    {
        if (hasOutgoing)
        {
            return Math.Atan2(outgoing.Y, outgoing.X) * 180.0 / Math.PI;
        }

        if (hasIncoming)
        {
            return Math.Atan2(-incoming.Y, -incoming.X) * 180.0 / Math.PI;
        }

        return 0.0;
    }

    private static (double CenterX, double CenterY) CalculateBoundsCenter(IReadOnlyList<LineShapePointModel> points)
    {
        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;

        foreach (LineShapePointModel p in points)
        {
            ExpandBounds(p.Anchor, ref minX, ref minY, ref maxX, ref maxY);
            if (p.IncomingControl.HasValue)
            {
                ExpandBounds(p.IncomingControl.Value, ref minX, ref minY, ref maxX, ref maxY);
            }
            if (p.OutgoingControl.HasValue)
            {
                ExpandBounds(p.OutgoingControl.Value, ref minX, ref minY, ref maxX, ref maxY);
            }
        }

        return ((minX + maxX) * 0.5, (minY + maxY) * 0.5);
    }

    private static void ExpandBounds(Point p, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        if (p.X < minX) minX = p.X;
        if (p.Y < minY) minY = p.Y;
        if (p.X > maxX) maxX = p.X;
        if (p.Y > maxY) maxY = p.Y;
    }

    private static void CopyAnimation(object target, string propertyName, double value)
    {
        object? animation = target.GetType().GetProperty(propertyName)?.GetValue(target);
        animation?.GetType()
            .GetMethod("CopyFrom", new[] { typeof(Animation) })
            ?.Invoke(animation, new object[] { new Animation(value) });
    }

    private static void SetProperty(object target, string propertyName, object value)
    {
        PropertyInfo? property = target.GetType().GetProperty(
            propertyName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        if (property is null || !property.CanWrite)
        {
            throw new InvalidOperationException($"{target.GetType().FullName}.{propertyName} was not writable.");
        }

        property.SetValue(target, value);
    }

    private static Type GetYmmType(string typeName)
    {
        return YmmAssembly.GetType(typeName, throwOnError: true)
            ?? throw new InvalidOperationException($"{typeName} was not found.");
    }
}
