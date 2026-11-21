using Microsoft.AspNetCore.RateLimiting;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using SavingsTracker.Avanza.Import;
using SavingsTracker.Persistence;
using SavingsTracker.Web;
using SavingsTracker.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents();

var databasePath = Path.Combine(
    builder.Environment.ContentRootPath,
    builder.Configuration["Storage:DatabasePath"] ?? "data/savingstracker.db");

var databaseDirectory = Path.GetDirectoryName(databasePath);
if (!string.IsNullOrEmpty(databaseDirectory))
{
    Directory.CreateDirectory(databaseDirectory);
}

var connection = Persistence.openConnection(ConnectionString.NewConnectionString(databasePath));
var database = connection.Item1;
var pending = connection.Item2;

var noParameters = FSharpList<Tuple<string, object>>.Empty;
var schemaTransaction = pending.beginTransaction();
database.execute(SavingsTracker.Broker.Transactions.schemaScript, noParameters);
database.execute(SavingsTracker.Broker.Overview.schemaScript, noParameters);
schemaTransaction.commit();

builder.Services.AddSingleton(new AppDatabase(connection));
builder.Services.AddSingleton<ImportOutcomeStore>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter(
        "import",
        limiter =>
        {
            limiter.PermitLimit = 1;
            limiter.Window = TimeSpan.FromSeconds(5);
            limiter.QueueLimit = 0;
        });
});

var app = builder.Build();

app.UseAntiforgery();
app.UseRateLimiter();

app.MapStaticAssets();
app.MapRazorComponents<App>();

app.MapPost("/import", async (HttpRequest request, AppDatabase database, ImportOutcomeStore outcomes) =>
{
    var form = await request.ReadFormAsync();
    var file = form.Files["file"];

    if (file is null || file.Length == 0)
    {
        outcomes.Set(FSharpResult<int, FSharpList<ImportError>>.NewError(
            FSharpList<ImportError>.Cons(
                ImportError.NewStorage("no file was uploaded"),
                FSharpList<ImportError>.Empty)));
        return Results.Redirect("/", permanent: false);
    }

    using var reader = new StreamReader(file.OpenReadStream());
    var text = await reader.ReadToEndAsync();

    outcomes.Set(Import.parse(database.Connection, text));

    return Results.Redirect("/", permanent: false);
}).RequireRateLimiting("import");

app.Run();
