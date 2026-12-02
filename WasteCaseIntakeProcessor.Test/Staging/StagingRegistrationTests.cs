using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingRegistrationTests
{
    [Fact]
    public async Task Application_registers_the_store_and_starts_without_reaching_mongo()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AWS:ServiceURL", "http://localhost:4566");
            builder.UseSetting("AWS:Region", "eu-west-2");
            builder.UseSetting("IntakeEventConsumer:ProcessingEnabled", "false");
            // Nothing listens here: start-up must not try to reach Mongo.
            builder.UseSetting("Mongo:DatabaseUri", "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=500");
        });
        using var http = factory.CreateClient();

        var health = await http.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.True(
            factory
                .Services.GetRequiredService<IServiceProviderIsService>()
                .IsService(typeof(IStagingSourceRecordStore))
        );
    }
}
