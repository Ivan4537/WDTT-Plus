using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Tarvis.App;

// Identity, profile, connection/actions, or a pair of nested groups. Wrap using
// their measured size, including text scaling, rather than screen breakpoints.
internal sealed class ConnectionHeaderPanel : Panel
{
    private const double Gap = 16, RowGap = 10;
    private bool profileBelow, connectionBelow;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count is not (2 or 3)) return new();
        double width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : double.PositiveInfinity;
        foreach (var child in Children) child.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        double identity = Children[0].DesiredSize.Width, profile = Children[1].DesiredSize.Width;
        if (Children.Count == 2)
        {
            double gap = identity > 0 && profile > 0 ? Gap : 0;
            profileBelow = identity + gap + profile > width;
            if (identity > width) Children[0].Measure(new(width, double.PositiveInfinity));
            if (profile > width) Children[1].Measure(new(width, double.PositiveInfinity));
            return new(Math.Min(width, profileBelow ? Math.Max(Children[0].DesiredSize.Width, Children[1].DesiredSize.Width) : identity + gap + profile),
                profileBelow ? Children[0].DesiredSize.Height + RowGap + Children[1].DesiredSize.Height : Math.Max(Children[0].DesiredSize.Height, Children[1].DesiredSize.Height));
        }
        profileBelow = identity + Gap + profile > width;
        connectionBelow = profileBelow || identity + Gap + profile + Gap + Children[2].DesiredSize.Width > width;
        if (profileBelow) Children[1].Measure(new(width, double.PositiveInfinity));
        if (connectionBelow) Children[2].Measure(new(width, double.PositiveInfinity));
        double topHeight = profileBelow ? Children[0].DesiredSize.Height : Math.Max(Children[0].DesiredSize.Height, Children[1].DesiredSize.Height);
        double height = topHeight + (profileBelow ? RowGap + Children[1].DesiredSize.Height : 0);
        height = connectionBelow ? height + RowGap + Children[2].DesiredSize.Height : Math.Max(height, Children[2].DesiredSize.Height);
        double desiredWidth = connectionBelow ? Math.Max(identity + (profileBelow ? 0 : Gap + profile),
            Math.Max(Children[1].DesiredSize.Width, Children[2].DesiredSize.Width)) : identity + Gap + profile + Gap + Children[2].DesiredSize.Width;
        return new(Math.Min(width, desiredWidth), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 2)
        {
            double firstHeight = profileBelow ? Children[0].DesiredSize.Height : finalSize.Height;
            Children[0].Arrange(new(0, 0, Math.Min(finalSize.Width, Children[0].DesiredSize.Width), firstHeight));
            double secondWidth = Math.Min(finalSize.Width, Children[1].DesiredSize.Width);
            Children[1].Arrange(new(finalSize.Width - secondWidth, profileBelow ? firstHeight + RowGap : 0,
                secondWidth, profileBelow ? Children[1].DesiredSize.Height : finalSize.Height));
            return finalSize;
        }
        if (Children.Count != 3) return finalSize;
        double identity = Math.Min(finalSize.Width, Children[0].DesiredSize.Width);
        double topHeight = connectionBelow
            ? profileBelow ? Children[0].DesiredSize.Height : Math.Max(Children[0].DesiredSize.Height, Children[1].DesiredSize.Height)
            : finalSize.Height;
        Children[0].Arrange(new(0, 0, identity, topHeight));
        double profileTop = profileBelow ? topHeight + RowGap : 0;
        double profileHeight = profileBelow ? Children[1].DesiredSize.Height : topHeight;
        double profileLeft = profileBelow ? 0 : identity + Gap;
        Children[1].Arrange(new(profileLeft, profileTop,
            Math.Max(0, Math.Min(finalSize.Width - profileLeft, Children[1].DesiredSize.Width)), profileHeight));
        double connectionTop = connectionBelow ? (profileBelow ? profileTop + profileHeight : topHeight) + RowGap : 0;
        double connectionWidth = connectionBelow ? finalSize.Width : Children[2].DesiredSize.Width;
        Children[2].Arrange(new(finalSize.Width - connectionWidth, connectionTop, connectionWidth,
            connectionBelow ? Children[2].DesiredSize.Height : topHeight));
        return finalSize;
    }
}
