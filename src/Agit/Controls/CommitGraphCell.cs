using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Agit.Services;

namespace Agit.Controls;

public sealed class CommitGraphCell : Control
{
    public const double LaneSpacing = 10.0;
    public const double LeftPadding = 6.0;
    private const double NodeRadius = 2.9;
    private const double MergeOuterRadius = 3.6;

    private static readonly IImmutableBrush[] Palette =
    [
        new ImmutableSolidColorBrush(Color.Parse("#2563EB")), // Blue
        new ImmutableSolidColorBrush(Color.Parse("#16A34A")), // Green
        new ImmutableSolidColorBrush(Color.Parse("#9333EA")), // Purple
        new ImmutableSolidColorBrush(Color.Parse("#EA580C")), // Orange
        new ImmutableSolidColorBrush(Color.Parse("#0891B2")), // Cyan
        new ImmutableSolidColorBrush(Color.Parse("#DB2777")), // Pink
        new ImmutableSolidColorBrush(Color.Parse("#CA8A04"))  // Gold
    ];

    private static readonly IImmutableBrush UncommittedBrush = new ImmutableSolidColorBrush(Color.Parse("#D97706"));
    private static readonly IImmutableBrush IncomingBrush = new ImmutableSolidColorBrush(Color.Parse("#0EA5E9"));
    private static readonly IImmutableBrush InnerDotLight = new ImmutableSolidColorBrush(Color.Parse("#FFFFFF"));

    private static readonly IPen[] SolidPens = Palette
        .Select(b => (IPen)new ImmutablePen(b, 1.5, lineCap: PenLineCap.Round))
        .ToArray();

    private static readonly IPen[] DashedPens = Palette
        .Select(b => (IPen)new ImmutablePen(b, 1.4, dashStyle: new ImmutableDashStyle([2.5, 2.5], 0), lineCap: PenLineCap.Round))
        .ToArray();

    private static readonly IPen UncommittedPen =
        new ImmutablePen(UncommittedBrush, 1.5, lineCap: PenLineCap.Round);

    private static readonly IPen UncommittedDashedPen =
        new ImmutablePen(UncommittedBrush, 1.4, dashStyle: new ImmutableDashStyle([2.5, 2.5], 0), lineCap: PenLineCap.Round);

    private static readonly IPen IncomingDashedPen =
        new ImmutablePen(IncomingBrush, 1.4, dashStyle: new ImmutableDashStyle([2.5, 2.5], 0), lineCap: PenLineCap.Round);

    public static readonly StyledProperty<CommitGraphRow?> GraphRowProperty =
        AvaloniaProperty.Register<CommitGraphCell, CommitGraphRow?>(nameof(GraphRow));

    public CommitGraphRow? GraphRow
    {
        get => GetValue(GraphRowProperty);
        set => SetValue(GraphRowProperty, value);
    }

    static CommitGraphCell()
    {
        AffectsRender<CommitGraphCell>(GraphRowProperty);
        AffectsMeasure<CommitGraphCell>(GraphRowProperty);
    }

    public static double ComputeWidthForLanes(int laneCount)
    {
        var lanes = Math.Clamp(laneCount, 1, 8);
        return Math.Max(18.0, LeftPadding * 2 + (lanes - 1) * LaneSpacing + 4.0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var desiredWidth = ComputeWidthForLanes(GraphRow?.MaxLaneCount ?? 1);
        var desiredHeight = double.IsInfinity(availableSize.Height) ? 26.0 : availableSize.Height;
        return new Size(desiredWidth, desiredHeight);
    }

    public override void Render(DrawingContext context)
    {
        var row = GraphRow;
        if (row is null)
        {
            return;
        }

        var height = Bounds.Height;
        if (height <= 0)
        {
            return;
        }

        var midY = height / 2.0;

        foreach (var edge in row.TopEdges)
        {
            var pen = GetEdgePen(edge, row.IsUncommitted, row.IsIncoming);
            DrawHalfEdge(context, pen, LaneX(edge.FromLane), -1.0, LaneX(edge.ToLane), midY);
        }

        foreach (var edge in row.BottomEdges)
        {
            var pen = GetEdgePen(edge, row.IsUncommitted, row.IsIncoming);
            DrawHalfEdge(context, pen, LaneX(edge.FromLane), midY, LaneX(edge.ToLane), height + 1.0);
        }

        var center = new Point(LaneX(row.CommitLane), midY);
        var nodeBrush = row.IsUncommitted
            ? UncommittedBrush
            : row.IsIncoming
                ? IncomingBrush
                : Palette[Math.Abs(row.CommitColorIndex) % Palette.Length];

        if (row.IsUncommitted)
        {
            context.DrawEllipse(InnerDotLight, UncommittedPen, center, NodeRadius + 0.3, NodeRadius + 0.3);
        }
        else if (row.IsMerge)
        {
            context.DrawEllipse(nodeBrush, null, center, MergeOuterRadius, MergeOuterRadius);
            context.DrawEllipse(InnerDotLight, null, center, 1.5, 1.5);
        }
        else
        {
            context.DrawEllipse(nodeBrush, null, center, NodeRadius, NodeRadius);
        }
    }

    private static double LaneX(int lane) => LeftPadding + Math.Min(lane, 7) * LaneSpacing;

    private static IPen GetEdgePen(GraphEdge edge, bool isUncommitted, bool isIncoming)
    {
        if (edge.IsDashed)
        {
            if (isUncommitted) return UncommittedDashedPen;
            if (isIncoming) return IncomingDashedPen;
            return DashedPens[Math.Abs(edge.ColorIndex) % DashedPens.Length];
        }

        return SolidPens[Math.Abs(edge.ColorIndex) % SolidPens.Length];
    }

    private static void DrawHalfEdge(DrawingContext context, IPen pen, double x1, double y1, double x2, double y2)
    {
        if (Math.Abs(x1 - x2) < 0.1)
        {
            context.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
            return;
        }

        var midY = (y1 + y2) / 2.0;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(x1, y1), isFilled: false);
            ctx.CubicBezierTo(new Point(x1, midY), new Point(x2, midY), new Point(x2, y2));
            ctx.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geometry);
    }
}
