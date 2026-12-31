using Pop.Core;

namespace Pop.Core.Tests;

public sealed class RingAppearanceTests
{
    [Fact]
    public void LegacyLayoutsHaveIndependentDefaultsAndMalformedFieldsCannotEraseValidFields()
    {
        var settings = AppSettings.FromJson("""
            {
              "ringAppearance": { "scale": 20, "shape": "triangle", "names": { "copy": " 拷贝 ", "count": 123 } },
              "appRingAppearances": { "CODE.exe": { "scale": 0.2, "shape": "circle", "names": { "COPY": "另存" } } },
              "appRings": { "code": ["copy", "count", "pin", "all"], "other": ["upper", "count", "pin", "all"] }
            }
            """);
        var defaults = settings.AppearanceFor("Notepad.exe");
        Assert.Equal(1.6, defaults.Scale);
        Assert.Equal(RingButtonShape.RoundedRectangle, defaults.Shape);
        Assert.Equal("拷贝", defaults.Title(Actions.Copy));
        Assert.Equal(Actions.Count.Title, defaults.Title(Actions.Count));
        var editor = settings.AppearanceFor(@"C:\Tools\Code.exe");
        Assert.Equal(0.8, editor.Scale);
        Assert.Equal(RingButtonShape.Circle, editor.Shape);
        Assert.Equal("另存", editor.Title(Actions.Copy));
        Assert.Equal(1, settings.AppearanceFor("other").Scale);
        Assert.Equal(1, new RingAppearance { Scale = double.NaN }.Scale);
        Assert.Equal("复制", Actions.Copy.Title);
    }

    [Fact]
    public void ApplicationStyleSurvivesBackupAndRemovingScopeAlsoRemovesItsNames()
    {
        var settings = new AppSettings();
        settings.RingAppearance.SetName("copy", "拷贝");
        settings.AddApplicationRing("Code.exe");
        var app = settings.AppearanceFor("code");
        Assert.Equal("拷贝", app.Title(Actions.Copy));
        app.SetName("copy", "专用");
        app.Shape = RingButtonShape.Square;
        app.Scale = 1.45;
        settings.AddApplicationRing("CODE");
        var backup = SettingsBackup.FromJson(new SettingsBackup(settings, []).ToJson());
        Assert.False(BackupPreview.Compare(backup, settings, []).HasChanges);
        settings.AppearanceFor("code").SetName("copy", " ");
        Assert.Equal("复制", app.Title(Actions.Copy));
        Assert.Equal("圆盘布局", Assert.Single(BackupPreview.Compare(backup, settings, []).Settings).Title);
        var restored = backup.Settings.AppearanceFor("code.exe");
        Assert.Equal("专用", restored.Title(Actions.Copy));
        Assert.Equal(1.45, restored.Scale);
        Assert.Equal(RingButtonShape.Square, restored.Shape);
        backup.Settings.RemoveApplicationRing("CODE.EXE");
        Assert.Empty(backup.Settings.AppRingAppearances);
        Assert.Equal("拷贝", backup.Settings.AppearanceFor("code").Title(Actions.Copy));
    }

    [Fact]
    public void ArrowKeysSkipUnavailableEntriesAndStillAllowInspectingAllDisabledRings()
    {
        static bool Available(int i) => i is 2 or 4;
        Assert.Equal(2, RingNavigation.Move(null, 1, 6, Available));
        Assert.Equal(4, RingNavigation.Move(null, -1, 6, Available));
        Assert.Equal(2, RingNavigation.Move(4, 1, 6, Available));
        Assert.Equal(4, RingNavigation.Move(2, -1, 6, Available));
        Assert.Equal(2, RingNavigation.Move(2, 1, 6, i => i == 2));
        Assert.Equal(3, RingNavigation.Move(2, 1, 6, _ => false));
        Assert.Equal(10, RingNavigation.NumberIndex(0xBD, 11));
        Assert.Equal(11, RingNavigation.NumberIndex(0xBB, 12));
        Assert.Null(RingNavigation.NumberIndex(0xBB, 11));
        Assert.Null(RingNavigation.NumberIndex(0xBD, 10));
        Assert.Equal("1234567890-=", string.Concat(Enumerable.Range(0, 12).Select(RingNavigation.KeyLabel)));
        Assert.Same(RingItems.Default, RingItems.For(RingItems.Default,
            ContentClassifier.Classify("https://example.org/"), id => id != "open"));
    }

    [Fact]
    public void ReleasingInsideVisibleHubOrOnItsOutlineAlwaysCancels()
    {
        var full = RingLayout.Full(6, new());
        Assert.Null(full.HitTest(0, -40, 6, 38));
        Assert.Null(full.HitTest(0, -RingLayout.HubRadius, 6, 38));
        Assert.Equal(0, full.HitTest(0, -RingLayout.HubRadius - 1, 6, 38));
        Assert.Null(full.HitTest(0, -48, 6, 50));

        var corner = RingLayout.At(new Rect(0, 0, 1920, 1080), 0, 0);
        Assert.True(corner.IsArc);
        Assert.Null(corner.HitTest(28, 28, corner.VisibleLimit, 38));
    }

    [Fact]
    public void ArcCrossingTwelveOClockKeepsItsOuterButtonsInsideTheInset()
    {
        // 半个按钮加上留白恰好 57 DIP。跨过正上方后，角度采样须与实际绘制一致。
        var style = new RingAppearance { Shape = RingButtonShape.Circle, Scale = 1.5 };
        var layout = RingLayout.At(new Rect(0, 0, 1920, 1080), 57, 529, count: 7, appearance: style);
        Assert.Equal(6, layout.VisibleLimit);
        Assert.Equal(361, layout.Angle(0, 6), 8);
        Assert.Equal(540, layout.Angle(5, 6), 8);
        for (var i = 0; i < 6; i++)
        {
            var (dx, dy) = layout.Center(i, 6);
            Assert.True(57 + dx - layout.ButtonWidth / 2 >= 6);
            Assert.Equal(i, layout.HitTest(dx, dy, 6, RingLayout.HubRadius));
        }
        Assert.Null(layout.HitTest(-100, 0, 6, RingLayout.HubRadius));
    }

    [Theory]
    [InlineData(RingButtonShape.Circle)]
    [InlineData(RingButtonShape.RoundedRectangle)]
    [InlineData(RingButtonShape.Square)]
    public void EveryVisibleButtonFitsAndHitsItsOwnSlot(RingButtonShape shape)
    {
        var work = new Rect(-1440, -100, 0, 800);
        (double X, double Y)[] points = [(-730, 400), (-1440, -100), (-1, 799), (-1392, 35), (-757, -95), (-18, 598), (-628, 796), (-1420, 580)];
        for (var count = 4; count <= 12; count++)
        foreach (var size in new[] { 0.8, 1, 1.6 })
        {
            var appearance = new RingAppearance { Scale = size, Shape = shape };
            var full = RingLayout.Full(count, appearance);
            foreach (var (x, y) in points)
            {
                var layout = RingLayout.At(work, x, y, count: count, appearance: appearance);
                Assert.Equal(full.ButtonWidth, layout.ButtonWidth);
                Assert.InRange(layout.Radius, full.Radius, full.Radius * 1.5);
                Assert.InRange(layout.VisibleLimit, 1, count);
                Assert.Null(layout.HitTest(0, 0, layout.VisibleLimit, 38));
                for (var i = 0; i < layout.VisibleLimit; i++)
                {
                    var (dx, dy) = layout.Center(i, layout.VisibleLimit);
                    Assert.Equal(i, layout.HitTest(dx, dy, layout.VisibleLimit, 38));
                    Assert.Equal(i, layout.HitTest(3 * dx, 3 * dy, layout.VisibleLimit, 38));
                    Assert.InRange(x + dx, work.Left + layout.ButtonWidth / 2, work.Right - layout.ButtonWidth / 2);
                    Assert.InRange(y + dy, work.Top + layout.ButtonHeight / 2, work.Bottom - layout.ButtonHeight / 2);
                    for (var j = 0; j < i; j++)
                    {
                        var (u, v) = layout.Center(j, layout.VisibleLimit);
                        Assert.True(Math.Abs(dx - u) >= layout.ButtonWidth + 4 || Math.Abs(dy - v) >= layout.ButtonHeight + 4);
                    }
                }
            }
        }
    }
}
