using AiTestLab.Api;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

try
{
    builder.Services.AddTestRunServices(builder.Configuration);
}
catch (InvalidOperationException)
{
    Console.Error.WriteLine("Storage startup failed: check Storage:Provider and ConnectionStrings:AiTestLab.");
    return 1;
}

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

await using var app = builder.Build();
if (await app.Services.CheckStorageAsync() is { } failure)
{
    Console.Error.WriteLine(failure);
    return 1;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

await app.StartAsync();
await app.WaitForShutdownAsync();
return 0;
