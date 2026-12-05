using DynamicNetworkProj.Services;
using DynamicNetworkProj.Shared.Services;
using DynamicNetworkProj.Shared.ViewModels;
using Microsoft.Extensions.Logging;

namespace DynamicNetworkProj
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            // Add device-specific services used by the DynamicNetworkProj.Shared project
            builder.Services.AddSingleton<IFormFactor, FormFactor>();

            // Model + ViewModel (MVVM)
            builder.Services.AddCampusNavigator();

            builder.Services.AddMauiBlazorWebView();

#if DEBUG
            builder.Services.AddBlazorWebViewDeveloperTools();
            builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
