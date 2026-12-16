using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Desktop;
using Doctor;

static class IndicatorScenario
{
    // Fixed controls must stay in the client area, not just be reachable by scrolling a parent.
    static void Pinned(MainWindow w, params FrameworkElement[] fields)
    {
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        foreach (var field in fields)
        {
            if (!field.IsVisible || field.ActualWidth < 1 || field.ActualHeight < 1)
                throw new Exception($"Invisible indicator control: {field.Name}");
            var position = field.TranslatePoint(new Point(), root);
            if (position.X < -1 || position.Y < -1 || position.X + field.ActualWidth > root.ActualWidth + 1 ||
                position.Y + field.ActualHeight > root.ActualHeight + 1)
                throw new Exception($"Indicator outside compact window: {field.Name}");
            for (var parent = VisualTreeHelper.GetParent(field); parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollViewer scroll && scroll.ScrollableHeight > 0)
                    throw new Exception($"Main screen still scrolls over {field.Name}");
        }
    }

    static void Click(Button button)
    {
        if (!button.IsEnabled) throw new Exception("Disabled " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void Copy(Button button, string expected)
    {
        if (!button.IsEnabled) throw new Exception("Cannot copy " + button.Name);
        // Never overwrite a developer's clipboard in a local smoke run.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        Click(button);
        if (Clipboard.GetText() != expected) throw new Exception($"Wrong clipboard text for {button.Name}");
    }

    public static async Task Run(Window owner, Action<string, Window?> capture)
    {
        var dir = Directory.CreateTempSubdirectory();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU", false);
            var settings = Path.Combine(dir.FullName, "preferences", "indicators.json");
            var circle = Path.Combine(dir.FullName, "circle.dxf");
            File.WriteAllText(circle, ("0 SECTION 2 HEADER 9 $ACADVER 1 AC1027 9 $INSUNITS 70 4 0 ENDSEC " +
                "0 SECTION 2 ENTITIES 0 CIRCLE 8 0 10 0 20 0 40 10 0 ENDSEC 0 EOF").Replace(' ', '\n'));
            MainWindow Open()
            {
                var window = new MainWindow(settings) { Owner = owner, Width = 1000, Height = 610, ShowActivated = false };
                window.Show();
                return window;
            }
            var w = Open();
            await w.LoadDrawing(circle);
            Pinned(w, w.PrecisionBox, w.CopyLength, w.CopyMass, w.CutLength, w.Mass, w.MaterialList,
                w.ThicknessInput, w.DensityInput, w.SetupButton);
            if (!w.CutLength.Text.Contains("62,832 мм") || w.CopyMass.IsEnabled || File.Exists(settings))
                throw new Exception("Wrong defaults, unsolicited save, or copyable missing mass");
            Click(w.SetupButton);
            w.MaterialList.SelectedIndex = 1;
            w.ThicknessInput.Text = "3";
            var metrics = w.View.ShapeMetrics!;
            w.PrecisionBox.SelectedItem = "4";
            var values = (IDictionary<string, string>)w.Indicators.ItemsSource;
            if (!w.CutLength.Text.Contains("62,8319 мм") || !w.Mass.Text.Contains("0,0074 кг") ||
                values["Габариты"] != "20,0000 × 20,0000 мм" || values["Площадь детали"] != "314,1593 мм²" ||
                values["Использование"] != "78,5398 %" || values["Внешние контуры"] != "1")
                throw new Exception("Selected precision did not apply to the entire indicator table");
            Pinned(w, w.Indicators, w.CopyLength, w.CopyMass, w.ThicknessInput);
            capture("compact-numbers", w);
            Copy(w.CopyLength, "62,8319");
            Copy(w.CopyMass, "0,0074");
            w.ThicknessInput.Text = "0,3";
            if (!w.Mass.Text.Contains("0,7398 г")) throw new Exception("Wrong scale for a sub-gram part");
            Copy(w.CopyMass, "0,7398");
            w.ThicknessInput.Text = "0";
            if (w.CopyMass.IsEnabled) throw new Exception("Copy retained the previous thickness");
            w.PrecisionBox.SelectedItem = "0";
            if (!w.CutLength.Text.Contains("63 мм") || metrics.CutLengthMm is not double raw ||
                Math.Abs(raw - 62.83185307179586) > 1e-10 || w.View.ShapeMetrics != metrics)
                throw new Exception("Display precision changed raw data");
            w.PrecisionBox.SelectedItem = "6";
            w.Close();

            CultureInfo.CurrentCulture = new CultureInfo("en-US", false);
            w = Open();
            await w.LoadDrawing(circle);
            if (!w.CutLength.Text.Contains("62.831853 мм") || w.PrecisionBox.SelectedItem as string != "6")
                throw new Exception("Precision did not survive restart, or locale was persisted");
            Copy(w.CopyLength, "62.831853");
            Click(w.SetupButton);
            await w.ApplyDfm(DfmProfile.Example);
            w.ApplyPrice(new Pricing(Tariff.Example, 3));
            Pinned(w, w.CostTotal, w.CopyLength, w.CopyMass, w.SummaryTab);
            if (!w.CostNotes.IsVisible || !w.DfmHint.IsVisible || !w.Stats.IsVisible)
                throw new Exception("Price, DFM or per-layer lengths not accessible in the summary");
            capture("compact-summary", w);
            var amount = w.CostTotal.Text;
            w.PartTab.IsSelected = true;
            w.PrecisionBox.SelectedItem = "2";
            if (w.CostTotal.Text != amount) throw new Exception("Precision changed tariff");
            Pinned(w, w.Indicators, w.MaterialList, w.DensityInput, w.ThicknessInput, w.CopyLength, w.CopyMass);
            capture("compact-indicators", w);
            w.JournalTab.IsSelected = true;
            w.UpdateLayout();
            if (!w.Journal.IsVisible) throw new Exception("Missing journal");
            var plate = Path.Combine(AppContext.BaseDirectory, "Plate.dxf");
            await w.LoadDrawing(plate);
            if (w.CopyLength.IsEnabled || w.CopyMass.IsEnabled) throw new Exception("Copyable missing measurements");
            await w.LoadDrawing(plate, true);
            w.Issues.SelectedItem = w.Issues.Items.Cast<Issue>().First(i => i.Fix == ActionKind.Duplicate);
            Pinned(w, w.Fix, w.CopyLength, w.CopyMass);
            if (!w.Detail.IsVisible) throw new Exception("Issue did not reveal its details");
            await w.Plan(null);
            w.PrecisionBox.SelectedItem = "3";
            Pinned(w, w.Fix, w.CancelPreview, w.CopyLength, w.CopyMass);
            if (!w.CutLength.Text.Contains("924.989 мм")) throw new Exception("Precision restored pre-preview values");
            Copy(w.CopyLength, "924.989");
            capture("compact-preview", w);
            Click(w.CancelPreview);
            Copy(w.CopyLength, "987.971");
            var partial = Path.Combine(dir.FullName, "partial.dxf");
            File.WriteAllText(partial, File.ReadAllText(circle).Replace("0\nENDSEC\n0\nEOF",
                "0\nINSERT\n8\n0\n2\nX\n0\nENDSEC\n0\nEOF"));
            await w.LoadDrawing(partial);
            if (!w.CutLength.Text.Contains("частично") || w.CopyLength.IsEnabled)
                throw new Exception("A partial length must not be copied as a complete measurement");

            var stale = Path.Combine(dir.FullName, "stale.dxf");
            File.Copy(plate, stale);
            await w.LoadDrawing(stale, true);
            await w.Plan(null);
            File.AppendAllText(stale, "\n");
            Click(w.Fix);
            w.PrecisionBox.SelectedItem = "1";
            if (w.CopyLength.IsEnabled || w.CopyMass.IsEnabled || !w.StatusText.Text.Contains("заново"))
                throw new Exception("Stale source allowed copying after precision change");
            w.Close();

            // A damaged preference is not a reason to refuse to open a drawing.
            File.WriteAllText(settings, "{bad");
            w = Open();
            await w.LoadDrawing(circle);
            if (!w.CutLength.Text.Contains("62.832 мм")) throw new Exception("Broken settings lost the default");
            w.Close();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            dir.Delete(true);
        }
    }
}
