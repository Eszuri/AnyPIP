using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AnyPip;

public partial class RegionSelectWindow : Window
{
    private Point _start;
    private bool _dragging;

    public Rect? SelectedRegion { get; private set; }

    public RegionSelectWindow(Rect windowBounds)
    {
        InitializeComponent();
        Left = windowBounds.X;
        Top = windowBounds.Y;
        Width = windowBounds.Width;
        Height = windowBounds.Height;

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Loaded += (_, _) => Activate();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(this);
        _dragging = true;
        CaptureMouse();
        SelectionBorder.Visibility = Visibility.Visible;
        SizeLabel.Visibility = Visibility.Visible;
        UpdateSelection(_start);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragging)
            UpdateSelection(e.GetPosition(this));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();

        var end = e.GetPosition(this);
        var local = RectFromPoints(_start, end);
        if (local.Width >= 24 && local.Height >= 24)
            SelectedRegion = local;
        Close();
    }

    private void UpdateSelection(Point current)
    {
        var r = RectFromPoints(_start, current);
        Canvas.SetLeft(SelectionBorder, r.X);
        Canvas.SetTop(SelectionBorder, r.Y);
        SelectionBorder.Width = r.Width;
        SelectionBorder.Height = r.Height;

        SizeText.Text = $"{(int)r.Width} × {(int)r.Height}";
        Canvas.SetLeft(SizeLabel, r.X);
        Canvas.SetTop(SizeLabel, Math.Max(0, r.Y - 24));
    }

    private static Rect RectFromPoints(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}