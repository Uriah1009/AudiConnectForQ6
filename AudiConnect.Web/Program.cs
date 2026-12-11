using AudiConnect;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
var builder=WebApplication.CreateBuilder(args);
// This release is deliberately loopback-only. Do not reverse-proxy this unauthenticated dashboard.
builder.WebHost.UseUrls("http://127.0.0.1:8080","http://[::1]:8080");
builder.WebHost.ConfigureKestrel(o=>o.Limits.MaxRequestBodySize=8192);
builder.Services.Configure<HostOptions>(o=>o.ShutdownTimeout=TimeSpan.FromSeconds(180));
builder.Logging.ClearProviders();builder.Logging.AddSimpleConsole();builder.Logging.AddFilter("Microsoft.AspNetCore",LogLevel.None);builder.Logging.AddFilter("System.Net.Http",LogLevel.None);
var mode=builder.Configuration["Audi:Mode"]??"Live";
if(mode is not ("Simulation" or "Live"))throw new InvalidOperationException("invalid_mode");
var folder=builder.Configuration["Audi:DataDirectory"];
if(string.IsNullOrWhiteSpace(folder))folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudiConnect.LiveV2");
if(!Path.IsPathFullyQualified(folder))throw new InvalidOperationException("private_data_requires_absolute_path");
var dataPath=Path.GetFullPath(Path.Combine(folder,mode.ToLowerInvariant()));
var contentPath=Path.GetFullPath(builder.Environment.ContentRootPath);
if(Path.GetRelativePath(contentPath,dataPath) is var relative && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar) && !Path.IsPathRooted(relative))throw new InvalidOperationException("private_data_must_be_outside_site");
var privateData=new PrivateData(dataPath);
builder.Services.AddSingleton(privateData);
var keys=Path.Combine(privateData.Path,"keys");Directory.CreateDirectory(keys);if(!OperatingSystem.IsWindows())File.SetUnixFileMode(keys,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
var protection=builder.Services.AddDataProtection().SetApplicationName("AudiConnect."+mode).PersistKeysToFileSystem(new DirectoryInfo(keys));
if(OperatingSystem.IsWindows())protection.ProtectKeysWithDpapi();
var transportMode=builder.Configuration["Audi:Transport"]??"Auto";
var useCurl=AudiTransport.SelectCurl(transportMode,AudiTransport.UseCurl);
builder.Services.AddSingleton<AudiProtocol>(s=>new AudiProtocol(AudiTransport.Create(s.GetRequiredService<IConfiguration>()["Audi:CurlPath"], contentPath, transportMode)));builder.Services.AddSingleton<TokenVault>();builder.Services.AddSingleton<AccessPinSettings>();builder.Services.AddSingleton<VehicleIdentity>();builder.Services.AddSingleton<Ledger>();builder.Services.AddSingleton<BatteryHealthService>();
builder.Services.AddSingleton(new FieldRegistry(Path.Combine(builder.Environment.ContentRootPath,"Services","vehicle-fields.json")));
builder.Services.AddSingleton<ApiDiagnostics>();builder.Services.AddSingleton<DriveProbeService>();builder.Services.AddSingleton<ApiExplorerService>();builder.Services.AddSingleton<SimulatedBackend>();builder.Services.AddSingleton<LiveBackend>();builder.Services.AddSingleton<IVehicleBackend>(s=>mode=="Simulation"?s.GetRequiredService<SimulatedBackend>():s.GetRequiredService<LiveBackend>());
builder.Services.AddSingleton<VehicleCoordinator>();builder.Services.AddHostedService(s=>s.GetRequiredService<VehicleCoordinator>());builder.Services.AddSingleton<LoginFlow>();builder.Services.AddHostedService<TripCollectionService>();
builder.Services.ConfigureHttpJsonOptions(o=>{o.SerializerOptions.UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow;});
var mapsEmbedKey=builder.Configuration["Audi:GoogleMapsEmbedApiKey"]?.Trim()??"";
var app=builder.Build();
if(mode=="Live")Console.WriteLine("[AudiConnect] API transport: "+(useCurl?"OpenSSL/LibreSSL curl":"native HttpClient")+" ("+transportMode+")");
app.Lifetime.ApplicationStopped.Register(privateData.Dispose);var csrf=AudiProtocol.RandomToken();bool simulation=mode=="Simulation";
app.Use(async (ctx,next)=>{
    ctx.Response.Headers.CacheControl="no-store";ctx.Response.Headers["X-Content-Type-Options"]="nosniff";ctx.Response.Headers["Referrer-Policy"]="no-referrer";ctx.Response.Headers["X-Frame-Options"]="DENY";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; frame-src 'self' https://www.google.com https://group.identity.vwgroup.io; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    var host=ctx.Request.Host;var peer=ctx.Connection.RemoteIpAddress;
    if(peer?.IsIPv4MappedToIPv6==true)peer=peer.MapToIPv4();
    if(peer==null||!IPAddress.IsLoopback(peer)||host.Port!=8080||host.Host.ToLowerInvariant() is not ("localhost" or "127.0.0.1")){ctx.Response.StatusCode=403;return;}
    var origin="http://"+host.Value;
    // Allow navigation to the static dashboard, including redirects from the Audi login.
    // Keep API reads, login initiation and all writes behind the existing origin checks.
    var path=ctx.Request.Path.Value ?? "";
    bool publicPage=(HttpMethods.IsGet(ctx.Request.Method)||HttpMethods.IsHead(ctx.Request.Method))
        && path is ("/" or "/index.html" or "/site.css" or "/app.js");
    bool oauthCallback=HttpMethods.IsGet(ctx.Request.Method)&&path=="/myaudi-callback";
    bool crossSite=ctx.Request.Headers["Sec-Fetch-Site"]=="cross-site";
    bool wrongOrigin=ctx.Request.Headers.Origin.Count>0&&ctx.Request.Headers.Origin!=origin;
    if((crossSite&&!publicPage&&!oauthCallback)||wrongOrigin){ctx.Response.StatusCode=403;return;}
    if(HttpMethods.IsPost(ctx.Request.Method)){
        var supplied=ctx.Request.Headers["X-CSRF-Token"].ToString();
        if(!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied),Encoding.UTF8.GetBytes(csrf))){ctx.Response.StatusCode=403;return;}
        if(!ctx.Request.HasJsonContentType()){ctx.Response.StatusCode=415;return;}
    }
    try{await next(ctx);}catch(AudiException e){if(!ctx.Response.HasStarted){ctx.Response.StatusCode=409;await ctx.Response.WriteAsJsonAsync(new{error=e.Code});}}catch(BadHttpRequestException){if(!ctx.Response.HasStarted){ctx.Response.StatusCode=400;await ctx.Response.WriteAsJsonAsync(new{error="invalid_request"});}}catch(Exception){if(!ctx.Response.HasStarted){ctx.Response.StatusCode=503;await ctx.Response.WriteAsJsonAsync(new{error="operation_failed"});}}
});
app.UseDefaultFiles();app.UseStaticFiles();
app.MapGet("/health",()=>Results.Ok(new{ok=true,mode}));
app.MapGet("/api/status",async(VehicleCoordinator coordinator,TokenVault vault,Ledger ledger,AccessPinSettings pins,VehicleIdentity identity,CancellationToken ct)=>{
    // Local metadata only: return a boolean, never the PIN or its authorization binding.
    bool accessPinConfigured=false;
    if(!simulation&&OperatingSystem.IsWindows()&&identity.Configured){
        try{accessPinConfigured=pins.LiveConfigured(await vault.AccessPinBinding(false,ct));}
        catch(Exception ex) when(ex is not OperationCanceledException){accessPinConfigured=false;}
    }
    return Results.Ok(new{status=coordinator.Status(),csrf,accessDemoConfigured=simulation&&pins.DemoConfigured,accessPinConfigured,auth=simulation?(object)new{hasTokens=false,blocked=false}:await vault.Status(),snapshot=ledger.History().FirstOrDefault(),mapsEmbedKey=simulation?"":mapsEmbedKey});
});
// Explicit CSRF-protected, local-only diagnostic read. Never query Audi from this endpoint.
app.MapPost("/api/diagnostics",async(ApiDiagnostics diagnostics,TokenVault vault,VehicleCoordinator coordinator,Ledger ledger,CancellationToken ct)=>{
    if(simulation)return Results.Ok(new{mode,report=(DiagnosticReport?)null});
    return await coordinator.Account(async()=>{
        if(!await vault.CanRead(ct)){diagnostics.Clear();return Results.Ok(new{mode,report=(DiagnosticReport?)null});}
        var report=diagnostics.Latest();var commands=diagnostics.Commands();
        if(report?.AccessEvidence is {} evidence){var last=commands.FirstOrDefault(c=>c.Command is "access_lock" or "access_unlock");
            if(last!=null)report=report with{AccessEvidence=evidence with{WriteSupport=last.Result=="vehicle_confirmed"?"vehicle_confirmed":last.Result=="already_set"?"already_set_no_write":last.Result=="failed"?"last_attempt_failed":"unconfirmed"}};
        }
        return Results.Ok(new{mode,report,commands,driveProbes=diagnostics.Probes(),batteryHealthProbe=ledger.LatestBatteryProbe(),rawCapture=diagnostics.RawStatus()});
    });
});
// Explicit local raw response capture; uses the existing loopback, CSRF and account checks.
app.MapPost("/api/diagnostics/raw",async(RawCaptureRequest request,ApiDiagnostics diagnostics,TokenVault vault,VehicleIdentity identity,VehicleCoordinator coordinator,CancellationToken ct)=>{
    if(simulation||!request.Confirmed||request.Action is not ("start" or "stop" or "clear" or "export"))return Results.BadRequest(new{error="live_probe_only"});
    return await coordinator.Account(async()=>{
        if(!identity.Configured||!await vault.CanRead(ct)){diagnostics.Clear();return Results.Conflict(new{error="login_required"});}
        if(request.Action=="export")return Results.Ok(diagnostics.ExportRaw());
        var state=request.Action switch{"start"=>diagnostics.StartRaw(),"stop"=>diagnostics.StopRaw(),_=>diagnostics.ClearRaw()};
        return Results.Ok(new{rawCapture=state});
    });
});
app.MapPost("/api/diagnostics/drive-probe",async(DriveProbeRequest request,DriveProbeService service,ApiDiagnostics diagnostics,TokenVault vault,VehicleIdentity identity,VehicleCoordinator coordinator,CancellationToken ct)=>{
    if(simulation||!request.Confirmed||request.Label is not ("on" or "off"))return Results.BadRequest(new{error="live_probe_only"});
    return await coordinator.Account(async()=>{
        if(!identity.Configured||!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});
        await service.Capture(request.Label,ct);
        return Results.Ok(new{driveProbes=diagnostics.Probes(),rawCapture=diagnostics.RawStatus()});
    });
});
// Local-only, explicit diagnostic GET exploration (POST to local API for CSRF protection).
app.MapPost("/api/diagnostics/explorer",async(ExplorerRequest request,ApiExplorerService explorer,ApiDiagnostics diagnostics,TokenVault vault,VehicleIdentity identity,VehicleCoordinator coordinator,CancellationToken ct)=>{
    if(simulation||!request.Confirmed)return Results.BadRequest(new{error="live_probe_only"});
    return await coordinator.Account(async()=>{
        if(!identity.Configured||!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});
        var results=await explorer.Query(request,ct);
        return Results.Ok(new{results,rawCapture=diagnostics.RawStatus()});
    });
});
app.MapGet("/api/camper/history",async(Ledger ledger,TokenVault vault,CancellationToken ct)=>{if(!simulation&&!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});return Results.Ok(ledger.CamperHistory());});
app.MapGet("/api/smart/history",async(Ledger ledger,TokenVault vault,CancellationToken ct)=>{if(!simulation&&!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});return Results.Ok(ledger.SmartHistory());});
// Optional, user-initiated read-only OEM query. A 403 for this optional job does not revoke normal vehicle reads.
app.MapGet("/api/battery/health",async(Ledger ledger,TokenVault vault,VehicleIdentity identity,CancellationToken ct)=>{
    if(!simulation&&(!identity.Configured||!await vault.CanRead(ct)))return Results.Conflict(new{error="login_required"});
    return Results.Ok(ledger.BatteryHealthView());
});
app.MapPost("/api/battery/health/probe",async(ResetRequest r,BatteryHealthService service,Ledger ledger,VehicleCoordinator coordinator,TokenVault vault,VehicleIdentity identity,CancellationToken ct)=>{
    if(simulation||!r.Confirmed)return Results.BadRequest(new{error="live_probe_only"});
    return await coordinator.Account(async()=>{if(!identity.Configured||!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});await service.Probe(ct);return Results.Ok(ledger.BatteryHealthView());});
});
app.MapPost("/api/battery/health/estimate",async(BatteryHealthEstimateRequest r,Ledger ledger,VehicleCoordinator coordinator,TokenVault vault,VehicleIdentity identity,CancellationToken ct)=>{
    return await coordinator.Account(async()=>{if(!simulation&&(!identity.Configured||!await vault.CanRead(ct)))return Results.Conflict(new{error="login_required"});ledger.SaveBatteryEstimate(BatteryHealthEstimator.Estimate(r,DateTimeOffset.UtcNow));return Results.Ok(ledger.BatteryHealthView());});
});
app.MapGet("/api/history",(Ledger ledger)=>ledger.History());
app.MapGet("/api/trips",(string from,string to,Ledger ledger)=>{
    if(!DateOnly.TryParseExact(from,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var first)||!DateOnly.TryParseExact(to,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var last)||last<first||last.DayNumber-first.DayNumber>365||first.Year<2000||last.Year>2100)return Results.BadRequest(new{error="invalid_date_range"});
    var offset=TimeSpan.FromHours(8);var range=ledger.Trips(new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),offset),new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue),offset));
    return Results.Ok(new{records=range.Records,truncated=range.Truncated,baseline=range.Baseline,mode});
});
app.MapGet("/api/charges",async(string from,string to,Ledger ledger,TokenVault vault,CancellationToken ct)=>{
    if(!simulation&&!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});
    if(!DateOnly.TryParseExact(from,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var first)||!DateOnly.TryParseExact(to,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var last)||last<first||last.DayNumber-first.DayNumber>365||first.Year<2000||last.Year>2100)return Results.BadRequest(new{error="invalid_date_range"});
    var offset=TimeSpan.FromHours(8);var range=ledger.Charges(new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),offset),new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue),offset));
    return Results.Ok(new{records=range.Records,truncated=range.Truncated,mode});
});
app.MapGet("/api/operations/{id}",(string id,Ledger ledger)=>Rules.ValidId(id)&&ledger.Find(id) is {} op?Results.Ok(op):Results.NotFound());
app.MapPost("/api/vehicle/configure",async(VinRequest request,VehicleCoordinator coordinator,VehicleIdentity identity)=>{if(simulation)return Results.Conflict(new{error="simulation_mode"});await coordinator.Account(()=>{identity.Set(request.Vin);return Task.FromResult(true);});return Results.Ok(new{vehicleConfigured=true});});
app.MapPost("/api/vehicle/change",async(ChangeVinRequest request,VehicleCoordinator coordinator,LoginFlow login,ApiDiagnostics diagnostics,HttpContext ctx)=>{
    if(simulation||!request.Confirmed)return Results.BadRequest(new{error="vin_confirmation_required"});
    var changed=await coordinator.ChangeVehicle(request.Vin,()=>{login.Clear();diagnostics.Clear();});
    if(changed)ctx.Response.Cookies.Delete("audi_login");
    return Results.Ok(new{vehicleConfigured=true,changed});
});
// VIN is private: return only on an explicit same-origin, CSRF-protected dialog request.
// Do not include it in periodically polled /api/status, history, or logs.
app.MapPost("/api/vehicle/identity", async (VehicleCoordinator coordinator, VehicleIdentity identity) => {
    if(simulation)return Results.NotFound();
    var vin=await coordinator.Account(()=>Task.FromResult(identity.Get()));
    return Results.Ok(new{vin});
});
// Local logout only. Keep VIN, history, operation deduplication and recovery flags.
app.MapPost("/api/account/logout",async(ResetRequest request,VehicleCoordinator coordinator,TokenVault vault,LoginFlow login,HttpContext ctx,ApiDiagnostics diagnostics)=>{
    if(simulation||!request.Confirmed)return Results.BadRequest();
    await coordinator.Account(async()=>{await vault.Clear();login.Clear();diagnostics.Clear();return true;});
    ctx.Response.Cookies.Delete("audi_login");
    return Results.Ok(new{loggedOut=true});
});
app.MapPost("/api/vehicle/reset",async(ResetRequest request,VehicleCoordinator coordinator,LoginFlow login,ApiDiagnostics diagnostics)=>{if(simulation||!request.Confirmed)return Results.BadRequest();await coordinator.Reset();login.Clear();diagnostics.Clear();return Results.Ok(new{accountReset=true});});
app.MapPost("/api/vehicle/{command}",(string command,CommandRequest request,VehicleCoordinator coordinator)=>{if(command is not ("read" or "refresh" or "start" or "restart" or "stop" or "temperature" or "charge_target" or "flash" or "horn"))return Results.NotFound();var op=coordinator.Submit(command,request);return Results.Json(op,statusCode:op.State=="failed"?409:202);});
// Local credential configuration and authorized CARIAD access.
app.MapPost("/api/access-settings/status",async(ResetRequest request,VehicleCoordinator coordinator,TokenVault vault,VehicleIdentity identity,AccessPinSettings pins,CancellationToken ct)=>{
    return await coordinator.Account(async()=>{
        if(simulation)return Results.Ok(new{configured=pins.DemoConfigured,canSave=true,simulation=true,liveWrite=false});
        var allowed=OperatingSystem.IsWindows()&&identity.Configured&&await vault.CanRead(ct);
        var binding=allowed?await vault.AccessPinBinding(false,ct):null;
        return Results.Ok(new{configured=pins.LiveConfigured(binding),canSave=allowed,simulation=false,liveWrite=allowed&&builder.Configuration.GetValue<bool>("Audi:EnableLiveAccess")});
    });
});
app.MapPost("/api/access-settings/save",async(AccessPinRequest request,VehicleCoordinator coordinator,TokenVault vault,VehicleIdentity identity,AccessPinSettings pins,CancellationToken ct)=>{
    return await coordinator.Account(async()=>{
        if(!request.Confirmed)return Results.BadRequest(new{error="pin_confirmation_required"});
        if(simulation){pins.SaveDemo(request.Pin);return Results.Ok(new{configured=true});}
        if(!OperatingSystem.IsWindows())return Results.Conflict(new{error="pin_windows_required"});
        if(!identity.Configured||!await vault.CanRead(ct))return Results.Conflict(new{error="login_required"});
        if(!AccessPinSettings.ValidPin(request.Pin))return Results.BadRequest(new{error="pin_invalid"});
        var binding=await vault.AccessPinBinding(true,ct);
        if(binding==null)return Results.Conflict(new{error="login_required"});
        pins.SaveLive(request.Pin,binding);return Results.Ok(new{configured=true});
    });
});
app.MapPost("/api/access-settings/remove",async(ResetRequest request,VehicleCoordinator coordinator,AccessPinSettings pins)=>{
    if(!request.Confirmed)return Results.BadRequest(new{error="pin_confirmation_required"});
    return await coordinator.Account(()=>{if(simulation)pins.ClearDemo();else pins.ClearLive();return Task.FromResult(Results.Ok(new{configured=false}));});
});
app.MapPost("/api/access/{action}",(string action,LockSimulationRequest request,VehicleCoordinator coordinator,AccessPinSettings pins)=>{
    if(action is not ("lock" or "unlock"))return Results.NotFound();
    if(simulation&&!request.ConfirmedParked)return Results.BadRequest(new{error="lock_confirmation_required"});
    if(simulation&&!pins.DemoConfigured)return Results.Conflict(new{error="lock_pin_not_configured"});
    var op=coordinator.Submit(action,new CommandRequest(request.RequestId,ConfirmedParked:request.ConfirmedParked));
    return Results.Json(op,statusCode:op.State=="failed"?409:202);
});
app.MapPost("/api/camper/{action}",(string action,CommandRequest request,VehicleCoordinator coordinator)=>{var command=action switch{"start"=>"camper","update"=>"camper_update","stop"=>"camper_stop",_=>null};if(command==null)return Results.NotFound();var op=coordinator.Submit(command,request);return Results.Json(op,statusCode:op.State=="failed"?409:202);});
app.MapPost("/api/simulation/battery",(BatteryRequest r,SimulatedBackend backend)=>{if(!simulation)return Results.NotFound();backend.SetBattery(r.Percent);return Results.Ok();});
app.MapPost("/api/simulation/drive",async(DriveRequest r,SimulatedBackend backend,VehicleCoordinator coordinator,CancellationToken ct)=>{if(!simulation)return Results.NotFound();backend.SetDrive(r.State);await coordinator.UpdateSimulatedDrive(ct);return Results.Ok();});
app.MapGet("/audi/start",async(HttpContext ctx,LoginFlow login,ApiDiagnostics diagnostics)=>{if(simulation||ctx.Request.Headers["Sec-Fetch-Site"]=="cross-site")return Results.Conflict(new{error="login_unavailable"});diagnostics.Clear();return Results.Redirect(await login.Begin(ctx));});
app.MapGet("/myaudi-callback",async(HttpContext ctx,LoginFlow login)=>{
    if(simulation||!string.Equals(ctx.Request.Host.Value,"localhost:8080",StringComparison.OrdinalIgnoreCase))return Results.BadRequest();
    // OAuth login is a top-level navigation; do not accept a framed callback.
    if(ctx.Request.Headers["Sec-Fetch-Dest"]=="iframe")return Results.BadRequest();
    await login.Finish(ctx,ctx.Request.QueryString.Value??"",false);return Results.Redirect("/");
});
app.MapPost("/audi/callback",async(CallbackRequest r,HttpContext ctx,LoginFlow login)=>{if(simulation)return Results.BadRequest();await login.Finish(ctx,LoginFlow.ParseCallback(r.Callback),true);return Results.Ok(new{authenticated=true});});
// The desktop launcher owns a private inherited stdin/stdout channel. No HTTP shutdown endpoint.
if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("AUDICONNECT_LAUNCHER_PIPE") == "1" && Console.IsInputRedirected && Console.IsOutputRedirected)
{
    app.Lifetime.ApplicationStarted.Register(() => {
        Console.WriteLine("AUDICONNECT_LAUNCHER_READY_V1|" + mode);
        Console.Out.Flush();
    });
    _ = Task.Run(async () => {
        try {
            while (await Console.In.ReadLineAsync() is string line) {
                if (line == "STOP") break;
            }
        } catch (IOException) { }
        finally { app.Lifetime.StopApplication(); }
    });
}
app.Run();
public sealed record VinRequest(string Vin);
public sealed record ChangeVinRequest(string? Vin,bool Confirmed);
public sealed record ResetRequest(bool Confirmed);
public sealed record BatteryRequest(double Percent);
public sealed record DriveRequest(string State);
public sealed record CallbackRequest(string Callback);

public sealed record LockSimulationRequest(string RequestId,bool ConfirmedParked);
public sealed record AccessPinRequest(string? Pin,bool Confirmed);
