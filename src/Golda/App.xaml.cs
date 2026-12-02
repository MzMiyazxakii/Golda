using Velopack;

namespace Golda;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        VelopackApp.Build().Run();
        base.OnStartup(e);
    }
}