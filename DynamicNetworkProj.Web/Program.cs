using DynamicNetworkProj.Shared.Services;
using DynamicNetworkProj.Shared.ViewModels;
using DynamicNetworkProj.Web.Components;
using DynamicNetworkProj.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Add device-specific services used by the DynamicNetworkProj.Shared project
builder.Services.AddSingleton<IFormFactor, FormFactor>();

// Model + ViewModel (MVVM), one navigator per visitor
builder.Services.AddCampusNavigator();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(
        typeof(DynamicNetworkProj.Shared._Imports).Assembly);

app.Run();
