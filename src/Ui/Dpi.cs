namespace PcLogbook.Ui;

static class Dpi
{
    /// <summary>A size given for a standard display, scaled to the display the control is on.</summary>
    public static int Px(this Control control, int pixels) => (int)Math.Round(pixels * control.DeviceDpi / 96.0);
}
