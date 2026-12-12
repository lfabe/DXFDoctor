using Doctor;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Desktop;

public partial class MarkWindow : Window
{
    readonly string file;
    public Marking? Choice { get; private set; }

    public MarkWindow(string first, int count)
    {
        InitializeComponent();
        file = first;
        Scope.Text = $"Файлов — {count}. Одна надпись на DXF. " +
            "{file} — имя без расширения, {n} — номер в порядке загрузки. Буквы станут прописными.";
        LabelText.Text = "{file}";
        Form.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Update()));
        Manual.Checked += (_, _) => Update();
        Manual.Unchecked += (_, _) => Update();
        Direction.SelectionChanged += (_, _) => Update();
        Update();
    }

    void Update()
    {
        PreviewButton.IsEnabled = false;
        SamplePath.Data = null;
        Dimensions.Text = "Проверьте параметры";
        Start.IsEnabled = LabelText.Text.Contains("{n}");
        try
        {
            static double Read(TextBox box) => double.TryParse(box.Text.Trim().Replace(',', '.'),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x)
                ? x : throw new ArgumentException("Введите значения в миллиметрах.");
            P? center = Manual.IsChecked == true ? new(Read(CenterX), Read(CenterY)) : null;
            Choice = new(LabelText.Text, Read(LetterHeight), Read(MarginInput), (MarkDirection)Direction.SelectedIndex,
                !Start.IsEnabled ? 1 : int.TryParse(Start.Text, out int n) ? n : 0, center);
            var lines = Choice.Sample(file);
            var geometry = new StreamGeometry();
            using (var pen = geometry.Open())
                foreach (var line in lines)
                {
                    pen.BeginFigure(new(line.A.X, -line.A.Y), false, false);
                    pen.LineTo(new(line.B.X, -line.B.Y), true, false);
                }
            SamplePath.StrokeThickness = Choice.HeightMm / 36;
            SamplePath.Data = geometry;
            double pad = SamplePath.StrokeThickness;
            SampleBounds.Width = geometry.Bounds.Width + pad * 2;
            SampleBounds.Height = Math.Max(Choice.HeightMm, geometry.Bounds.Height) + pad * 2;
            Canvas.SetLeft(SamplePath, pad - geometry.Bounds.Left);
            Canvas.SetTop(SamplePath, pad - geometry.Bounds.Top + (SampleBounds.Height - pad * 2 - geometry.Bounds.Height) / 2);
            Dimensions.Text = $"Первый файл   ·   ширина {geometry.Bounds.Width:0.##} мм   ·   гравировка {lines.Sum(l => l.Length):0.##} мм";
            Hint.Text = "";
            PreviewButton.IsEnabled = true;
        }
        catch (ArgumentException e) { Hint.Text = e.Message; }
    }
    void FileTemplate(object sender, RoutedEventArgs e) => LabelText.Text = "{file}";
    void NumberTemplate(object sender, RoutedEventArgs e) => LabelText.Text = "{n}";
    void Both(object sender, RoutedEventArgs e) => LabelText.Text = "{n} {file}";
    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
