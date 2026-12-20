using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using ShiftIdentity.Auth.Sample.Web;
using ShiftIdentity.Auth.Sample.Web.Api;
using ShiftSoftware.ShiftBlazor.Extensions;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The API serves this app, so both have one address.
var address = builder.HostEnvironment.BaseAddress;

builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(address) });

// MudBlazor, the messages and the form of the profile page.
builder.Services.AddShiftBlazor(x => x.ShiftConfiguration = o => o.BaseAddress = address);

builder.Services.AddAccountClient();

// The tokens are kept in the browser, for this app's pages in every tab.
builder.Services.AddScoped<ISessionStorage, BrowserSessionStorage>();

await builder.Build().RunAsync();
