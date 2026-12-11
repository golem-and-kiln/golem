using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace DecompObserver.Views;

/// <summary>
/// Builds crisp vector Xbox controller and keyboard/mouse input badges for binding buttons.
/// </summary>
internal static class XboxGlyphBuilder
{
    public static Control BuildControllerBadge(string binding)
    {
        string raw = (binding ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("Unbound", StringComparison.OrdinalIgnoreCase))
        {
            return new TextBlock
            {
                Text = "—",
                FontSize = 12,
                Foreground = Brush("#64748B"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        string norm = raw.ToUpperInvariant();
        if (norm is "A" or "B" or "X" or "Y")
        {
            (string fill, string stroke, string fg) = norm switch
            {
                "A" => ("#15803D", "#22C55E", "#F0FDF4"),
                "B" => ("#991B1B", "#EF4444", "#FEF2F2"),
                "X" => ("#1E40AF", "#3B82F6", "#EFF6FF"),
                _ => ("#92400E", "#F59E0B", "#FFFBEB")
            };
            return new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(999),
                Background = Brush(fill),
                BorderBrush = Brush(stroke),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = norm,
                    FontSize = 11.5,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = Brush(fg),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        if (norm is "LB" or "RB")
        {
            return new Border
            {
                Height = 20,
                MinWidth = 34,
                CornerRadius = new CornerRadius(9, 9, 3, 3),
                Background = Brush("#1E293B"),
                BorderBrush = Brush("#64748B"),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(8, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = norm,
                    FontSize = 10.5,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = Brush("#F8FAFC"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        if (norm is "LT" or "RT")
        {
            return new Border
            {
                Height = 22,
                MinWidth = 32,
                CornerRadius = new CornerRadius(4, 4, 9, 9),
                Background = Brush("#1E293B"),
                BorderBrush = Brush("#38BDF8"),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(8, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = norm,
                    FontSize = 10.5,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = Brush("#BAE6FD"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        if (norm is "START" or "MENU")
        {
            var icon = new Canvas { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            icon.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(999),
                Background = Brush("#1E293B"),
                BorderBrush = Brush("#64748B"),
                BorderThickness = new Thickness(1.2)
            });
            icon.Children.Add(new PathShape
            {
                Data = Geometry.Parse("M 5,6 H 13 M 5,9 H 13 M 5,12 H 13"),
                Stroke = Brush("#F8FAFC"),
                StrokeThickness = 1.5,
                StrokeLineCap = PenLineCap.Round
            });
            return WrapWithLabel(icon, "Menu", "#E2E8F0");
        }

        if (norm is "BACK / VIEW" or "BACK" or "VIEW" or "SELECT")
        {
            var icon = new Canvas { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            icon.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(999),
                Background = Brush("#1E293B"),
                BorderBrush = Brush("#64748B"),
                BorderThickness = new Thickness(1.2)
            });
            icon.Children.Add(new PathShape
            {
                Data = Geometry.Parse("M 5,5 H 10 V 10 H 5 Z M 8,8 H 13 V 13 H 8 Z"),
                Stroke = Brush("#F8FAFC"),
                StrokeThickness = 1.2
            });
            return WrapWithLabel(icon, "View", "#E2E8F0");
        }

        if (norm.StartsWith("D-PAD", StringComparison.Ordinal))
        {
            string dir = norm.Length > 5 ? norm[5..].Trim() : "";
            var dpad = BuildDpadGlyph(dir);
            string label = dir.Length == 0 ? "D-Pad" : $"D-Pad {ToDirArrow(dir)}";
            return WrapWithLabel(dpad, label, "#CBD5E1");
        }

        if (norm.StartsWith("LEFT STICK", StringComparison.Ordinal)
            || norm.StartsWith("RIGHT STICK", StringComparison.Ordinal)
            || norm is "LS CLICK" or "RS CLICK")
        {
            bool isRight = norm.StartsWith("RIGHT", StringComparison.Ordinal) || norm == "RS CLICK";
            bool isClick = norm.EndsWith("CLICK", StringComparison.Ordinal);
            string letter = isRight ? "R" : "L";
            string dir = "";
            if (!isClick)
            {
                int idx = norm.IndexOf("STICK", StringComparison.Ordinal);
                if (idx >= 0) dir = norm[(idx + 5)..].Trim();
            }

            var stick = BuildStickGlyph(letter, isClick, dir);
            string label = isClick
                ? (isRight ? "R3 Click" : "L3 Click")
                : (string.IsNullOrEmpty(dir) ? (isRight ? "Right Stick" : "Left Stick") : $"{(isRight ? "RS" : "LS")} {ToDirArrow(dir)}");
            return WrapWithLabel(stick, label, "#E2E8F0");
        }

        return new TextBlock
        {
            Text = raw,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush("#E2E8F0"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    public static Control BuildKbmBadge(string binding)
    {
        string raw = (binding ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("Unbound", StringComparison.OrdinalIgnoreCase))
        {
            return new TextBlock
            {
                Text = "—",
                FontSize = 12,
                Foreground = Brush("#64748B"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        if (raw.StartsWith("Mouse", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("Scroll", StringComparison.OrdinalIgnoreCase))
        {
            var mouseGlyph = BuildMouseGlyph(raw);
            string label = raw switch
            {
                "Mouse Left" => "LMB",
                "Mouse Right" => "RMB",
                "Mouse Middle" => "MMB",
                "Mouse Move" => "Mouse",
                "Mouse 4" => "Mouse 4",
                "Mouse 5" => "Mouse 5",
                "Scroll Up" => "Wheel ↑",
                "Scroll Down" => "Wheel ↓",
                _ => raw
            };
            return WrapWithLabel(mouseGlyph, label, "#E2E8F0");
        }

        return new Border
        {
            MinWidth = 26,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            Background = Brush("#1B202E"),
            BorderBrush = Brush("#475569"),
            BorderThickness = new Thickness(1, 1, 1, 2),
            Padding = new Thickness(8, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = raw,
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = Brush("#F8FAFC"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static Control BuildStickGlyph(string letter, bool isClick, string dir)
    {
        var canvas = new Canvas { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
        canvas.Children.Add(new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(999),
            Background = Brush("#1E293B"),
            BorderBrush = Brush(isClick ? "#38BDF8" : "#64748B"),
            BorderThickness = new Thickness(isClick ? 1.8 : 1.3),
            Child = new TextBlock
            {
                Text = letter,
                FontSize = 10,
                FontWeight = FontWeight.ExtraBold,
                Foreground = Brush("#F8FAFC"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        Canvas.SetLeft(canvas.Children[0], 1);
        Canvas.SetTop(canvas.Children[0], 1);

        if (!string.IsNullOrEmpty(dir))
        {
            string? arrowData = dir switch
            {
                "UP" => "M 8,1 L 11,-2 L 14,1",
                "DOWN" => "M 8,21 L 11,24 L 14,21",
                "LEFT" => "M 1,8 L -2,11 L 1,14",
                "RIGHT" => "M 21,8 L 24,11 L 21,14",
                _ => null
            };
            if (arrowData is not null)
            {
                canvas.Children.Add(new PathShape
                {
                    Data = Geometry.Parse(arrowData),
                    Stroke = Brush("#38BDF8"),
                    StrokeThickness = 1.6,
                    StrokeLineCap = PenLineCap.Round
                });
            }
        }
        return canvas;
    }

    private static Control BuildDpadGlyph(string dir)
    {
        var canvas = new Canvas { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        canvas.Children.Add(new PathShape
        {
            Data = Geometry.Parse("M 7,1 H 13 V 7 H 19 V 13 H 13 V 19 H 7 V 13 H 1 V 7 H 7 Z"),
            Fill = Brush("#1E293B"),
            Stroke = Brush("#64748B"),
            StrokeThickness = 1.2
        });

        string? highlight = dir switch
        {
            "UP" => "M 8,2 H 12 V 8 H 8 Z",
            "DOWN" => "M 8,12 H 12 V 18 H 8 Z",
            "LEFT" => "M 2,8 H 8 V 12 H 2 Z",
            "RIGHT" => "M 12,8 H 18 V 12 H 12 Z",
            _ => null
        };
        if (highlight is not null)
        {
            canvas.Children.Add(new PathShape
            {
                Data = Geometry.Parse(highlight),
                Fill = Brush("#38BDF8")
            });
        }
        return canvas;
    }

    private static Control BuildMouseGlyph(string raw)
    {
        var canvas = new Canvas { Width = 16, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        canvas.Children.Add(new Border
        {
            Width = 14,
            Height = 18,
            CornerRadius = new CornerRadius(7),
            Background = Brush("#1B202E"),
            BorderBrush = Brush("#64748B"),
            BorderThickness = new Thickness(1.2)
        });
        Canvas.SetLeft(canvas.Children[0], 1);
        Canvas.SetTop(canvas.Children[0], 1);

        string norm = raw.ToUpperInvariant();
        if (norm == "MOUSE LEFT")
        {
            var lmb = new Border
            {
                Width = 6,
                Height = 7,
                CornerRadius = new CornerRadius(5, 0, 0, 0),
                Background = Brush("#38BDF8")
            };
            Canvas.SetLeft(lmb, 2);
            Canvas.SetTop(lmb, 2);
            canvas.Children.Add(lmb);
        }
        else if (norm == "MOUSE RIGHT")
        {
            var rmb = new Border
            {
                Width = 6,
                Height = 7,
                CornerRadius = new CornerRadius(0, 5, 0, 0),
                Background = Brush("#38BDF8")
            };
            Canvas.SetLeft(rmb, 8);
            Canvas.SetTop(rmb, 2);
            canvas.Children.Add(rmb);
        }
        else if (norm is "MOUSE MIDDLE" or "SCROLL UP" or "SCROLL DOWN")
        {
            var wheel = new Border
            {
                Width = 3,
                Height = 5,
                CornerRadius = new CornerRadius(1.5),
                Background = Brush("#38BDF8")
            };
            Canvas.SetLeft(wheel, 6.5);
            Canvas.SetTop(wheel, 4);
            canvas.Children.Add(wheel);
        }
        else if (norm == "MOUSE MOVE")
        {
            canvas.Children.Add(new PathShape
            {
                Data = Geometry.Parse("M 4,13 L 12,13 M 8,9 L 8,17"),
                Stroke = Brush("#38BDF8"),
                StrokeThickness = 1.3,
                StrokeLineCap = PenLineCap.Round
            });
        }
        else
        {
            canvas.Children.Add(new PathShape
            {
                Data = Geometry.Parse("M 2,9 H 14 M 8,2 V 9"),
                Stroke = Brush("#64748B"),
                StrokeThickness = 1
            });
        }

        return canvas;
    }

    private static StackPanel WrapWithLabel(Control glyph, string label, string fgHex) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 7,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            glyph,
            new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush(fgHex),
                VerticalAlignment = VerticalAlignment.Center
            }
        }
    };

    private static string ToDirArrow(string dir) => dir switch
    {
        "UP" => "↑",
        "DOWN" => "↓",
        "LEFT" => "←",
        "RIGHT" => "→",
        _ => dir
    };

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}
