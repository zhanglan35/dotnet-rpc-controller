using System.Net;
using System.Reflection;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RpcController.AspNetCore;

/// <summary>
/// A plain marker attribute, the shape most applications use to carry
/// their own authorization or documentation data on an RPC contract.
/// </summary>
[AttributeUsage(AttributeTargets.Interface | AttributeTargets.Method, AllowMultiple = true)]
public sealed class MetadataMarkerAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}

[HttpRoute("/metadata-rpc")]
[MetadataMarker("service")]
public interface IMetadataRpcService : IRpcController
{
    /// <summary>
    /// Declares [AllowAnonymous] on the interface, which C# never inherits to the implementation.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("interface-anonymous")]
    string InterfaceAnonymous();

    /// <summary>
    /// Declares [AllowAnonymous] on the implementation instead.
    /// </summary>
    [HttpGet("implementation-anonymous")]
    string ImplementationAnonymous();

    [MetadataMarker("secured-action")]
    [HttpGet("secured")]
    string Secured();
}

public class MetadataRpcController : ControllerBase, IMetadataRpcService
{
    public string InterfaceAnonymous() => "interface";

    [AllowAnonymous]
    public string ImplementationAnonymous() => "implementation";

    public string Secured() => "secured";
}

public class RpcServerSideMetadataTest : IClassFixture<MetadataHttpServerFixture>
{
    private readonly MetadataHttpServerFixture _fixture;

    public RpcServerSideMetadataTest(MetadataHttpServerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void AllowAnonymousOnInterface_IsVisibleInEndpointMetadata()
    {
        _fixture.GetAction(nameof(IMetadataRpcService.InterfaceAnonymous))
            .EndpointMetadata.OfType<IAllowAnonymous>().ShouldNotBeEmpty();
    }

    [Fact]
    public void AllowAnonymousOnImplementation_IsPreservedInEndpointMetadata()
    {
        _fixture.GetAction(nameof(IMetadataRpcService.ImplementationAnonymous))
            .EndpointMetadata.OfType<IAllowAnonymous>().ShouldNotBeEmpty();
    }

    [Fact]
    public void ActionWithoutAllowAnonymous_HasNoAnonymousMetadata()
    {
        _fixture.GetAction(nameof(IMetadataRpcService.Secured))
            .EndpointMetadata.OfType<IAllowAnonymous>().ShouldBeEmpty();
    }

    [Fact]
    public void MarkerOnInterfaceType_IsVisibleOnEveryAction()
    {
        var actionNames = new[]
        {
            nameof(IMetadataRpcService.InterfaceAnonymous),
            nameof(IMetadataRpcService.ImplementationAnonymous),
            nameof(IMetadataRpcService.Secured)
        };

        foreach (var actionName in actionNames)
        {
            _fixture.GetAction(actionName)
                .EndpointMetadata.OfType<MetadataMarkerAttribute>()
                .Select(x => x.Value)
                .ShouldContain("service");
        }
    }

    [Fact]
    public void MarkerOnInterfaceMethod_IsVisibleOnThatActionOnly()
    {
        _fixture.GetAction(nameof(IMetadataRpcService.Secured))
            .EndpointMetadata.OfType<MetadataMarkerAttribute>()
            .Select(x => x.Value)
            .ShouldContain("secured-action");

        _fixture.GetAction(nameof(IMetadataRpcService.InterfaceAnonymous))
            .EndpointMetadata.OfType<MetadataMarkerAttribute>()
            .Select(x => x.Value)
            .ShouldNotContain("secured-action");
    }

    [Theory]
    [InlineData("/metadata-rpc/interface-anonymous", "interface")]
    [InlineData("/metadata-rpc/implementation-anonymous", "implementation")]
    public async Task AnonymousRequest_IsAllowed_UnderFallbackPolicy(string url, string expected)
    {
        var client = _fixture.CreateClient();
        var response = await client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe(expected);
    }

    [Fact]
    public async Task AnonymousRequest_IsRejected_UnderFallbackPolicy()
    {
        var client = _fixture.CreateClient();
        var response = await client.GetAsync("/metadata-rpc/secured");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}

/// <summary>
/// Never authenticates, so every request reaches authorization as an anonymous user.
/// </summary>
public class UnauthenticatedHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        return Task.FromResult(AuthenticateResult.NoResult());
    }
}

/// <summary>
/// Starts a web application that requires an authenticated user by default,
/// so [AllowAnonymous] has to reach the endpoint metadata to have any effect.
/// </summary>
public class MetadataHttpServerFixture : IDisposable
{
    private const string SchemeName = "Test";

    private readonly WebApplication _app;

    public MetadataHttpServerFixture()
    {
        _app = StartServer();
    }

    public void Dispose()
    {
        _app?.StopAsync().Wait();
        GC.SuppressFinalize(this);
    }

    public HttpClient CreateClient()
    {
        return _app.GetTestClient();
    }

    public ControllerActionDescriptor GetAction(string actionName)
    {
        return _app.Services
            .GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Single(x => x.ControllerTypeInfo == typeof(MetadataRpcController).GetTypeInfo() && x.ActionName == actionName);
    }

    private static WebApplication StartServer()
    {
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.UseTestServer();
        builder.Services
            .AddControllers(options => options.Conventions.Add(new RpcServerSideConvention()))
            .AddApplicationPart(typeof(MetadataRpcController).Assembly);

        builder.Services
            .AddAuthentication(SchemeName)
            .AddScheme<AuthenticationSchemeOptions, UnauthenticatedHandler>(SchemeName, null);

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });

        var app = builder.Build();

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

        app.Start();

        return app;
    }
}
