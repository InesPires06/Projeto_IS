using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Configura o servidor para escutar na porta 8765 (Secção 2.4 do Enunciado)
builder.WebHost.UseUrls("http://0.0.0.0:8765");

// Regista os serviços de Controllers e Swagger (Ficha 03)
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "SOLID.Middleware.xml"));

    // O corpo do POST no canal é um JsonElement: mostra um exemplo real em vez de "string"
    options.MapType<JsonElement>(() => new OpenApiSchema
    {
        Type = JsonSchemaType.Object,
        Example = new JsonObject
        {
            ["res-type"] = "data-record",
            ["resource-name"] = "dr2",
            ["content-type"] = "text/plain",
            ["content"] = "42",
            ["dt-expiration"] = ""
        }
    });
});
//Remove expired resources every second
builder.Services.AddHostedService<SOLID.Middleware.Services.ExpirationService>();

var app = builder.Build();

// Ativa a interface Swagger em http://localhost:8765/swagger
app.UseSwagger();
app.UseSwaggerUI();

app.MapControllers();

app.Run();