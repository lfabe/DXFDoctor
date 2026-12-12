using System.Globalization;
using System.Windows;
using Doctor;

namespace Desktop;

public partial class OptimizeWindow : Window
{
    public OptimizationOptions? Choice { get; private set; }
    public OptimizeWindow(int files, double suggested)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Scope.Text = $"Файлов для проверки — {files}. Объединяются соседние отрезки с одинаковыми атрибутами на одном слое.";
        Tolerance.Text = suggested.ToString("0.########");
    }

    internal OptimizationOptions Read()
    {
        bool approximate = Approximate.IsChecked == true;
        double mm = 0;
        if (approximate && (!double.TryParse(Tolerance.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out mm) || mm <= 0 || mm > 1000))
            throw new ArgumentException("Введите положительный допуск до 1000 мм или выберите точное объединение.");
        return new(mm, Polylines.IsChecked == true, approximate && Curves.IsChecked == true);
    }

    void PreviewClick(object sender, RoutedEventArgs e)
    {
        try { Choice = Read(); DialogResult = true; }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Tolerance.Focus();
        }
    }
}
