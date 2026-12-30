var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddEmail();
builder.AddJobs();
builder.AddStorage();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddTenancy();
builder.Services.AddCompliance();
builder.AddBilling();
builder.Services.AddScoped<AppEvents>();
builder.AddRealtime();
builder.Services.AddFiles();
builder.Services.AddDesk();
builder.AddDemo();

var app = builder.Build();

app.UseDemo();
app.UseApiDefaults();
app.UseRealtime();
app.UseWebApp();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapPublicDeskEndpoints();
v1.MapDeskEndpoints();
v1.MapFileEndpoints();
v1.MapRealtimeEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
v1.MapOrganizationEndpoints();
v1.MapComplianceEndpoints();
v1.MapBillingEndpoints();
v1.MapDemoEndpoints(app.Configuration);

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapAuditAdminEndpoints();
admin.MapOrganizationAdminEndpoints();
admin.MapApprovalAdminEndpoints();
admin.MapBillingAdminEndpoints();
admin.MapImpersonationAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

app.MapJobsDashboard();
app.MapWebAppFallback();

// Storage first: the development seed stores the sample tickets' files.
await app.PrepareStorageAsync();
await app.PrepareDatabaseAsync();
await app.RunAsync();
