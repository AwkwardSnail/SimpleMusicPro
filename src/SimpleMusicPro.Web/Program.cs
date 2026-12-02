using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using SimpleMusicPro.Web;

// SimpleMusic Pro in the browser: everything runs here, on the visitor's computer. Files are opened from their
// disk and saved back to it as downloads; nothing is sent anywhere.
var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
await builder.Build().RunAsync();
