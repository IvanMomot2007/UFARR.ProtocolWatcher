using ImageMagick;

namespace UFARR.ProtocolWatcher
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();

            MagickNET.SetGhostscriptDirectory(AppContext.BaseDirectory);

            Application.Run(new Form1());
        }
    }
}