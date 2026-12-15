using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

public class EnterpriseSecurityCspAndApiTests : IClassFixture<EnterpriseSecurityCspAndApiTests.SecurityApiFactory>
{
    private const string TestApiKey = "phase4-integration-test-key-2026";
    private readonly SecurityApiFactory _factory;

    public EnterpriseSecurityCspAndApiTests(SecurityApiFactory factory)
    {
        _factory = factory;
    }

    public class SecurityApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = "Phase4SecurityApiDb_" + Guid.NewGuid();
        private readonly IServiceProvider _inMemoryProvider = new ServiceCollection()
            .AddEntityFrameworkInMemoryDatabase()
            .BuildServiceProvider();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("IntegrationApi:ApiKey", TestApiKey);
            builder.ConfigureServices(services =>
            {
                var efDescriptors = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<ApplicationDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.GetGenericTypeDefinition().FullName != null &&
                         d.ServiceType.GetGenericTypeDefinition().FullName!.Contains("IDbContextOptionsConfiguration")))
                    .ToList();

                foreach (var d in efDescriptors)
                {
                    services.Remove(d);
                }

                services.AddDbContext<ApplicationDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_dbName)
                        .UseInternalServiceProvider(_inMemoryProvider)
                        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                });

                services.AddAuthentication("ConditionalTestAuth")
                    .AddScheme<AuthenticationSchemeOptions, ConditionalTestAuthHandler>("ConditionalTestAuth", _ => { });

                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = "ConditionalTestAuth";
                    options.DefaultChallengeScheme = "ConditionalTestAuth";
                    options.DefaultForbidScheme = "ConditionalTestAuth";
                    options.DefaultScheme = "ConditionalTestAuth";
                    options.DefaultSignInScheme = "ConditionalTestAuth";
                });
            });
        }
    }

    public class ConditionalTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public ConditionalTestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Auth", out var roleHeader) ||
                string.IsNullOrWhiteSpace(roleHeader.FirstOrDefault()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var role = roleHeader.First()!.Trim();
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "950"),
                new Claim(ClaimTypes.Name, "phase4admin"),
                new Claim(ClaimTypes.Role, role),
                new Claim(ClaimTypes.GivenName, "Phase 4 Security Admin")
            };

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "ConditionalTestAuth"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "ConditionalTestAuth")));
        }
    }

    [Fact]
    public async Task SecurityHeaders_IncludePerRequestNonceCspMatchingInlineScripts()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var resp1 = await client.GetAsync("/Account/Login");
        var resp2 = await client.GetAsync("/Account/Login");

        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);

        var csp1 = resp1.Headers.GetValues("Content-Security-Policy").Single();
        var csp2 = resp2.Headers.GetValues("Content-Security-Policy").Single();

        csp1.Should().Contain("object-src 'none'");
        csp1.Should().Contain("base-uri 'none'");
        csp1.Should().Contain("form-action 'self'");

        var scriptSrcMatch1 = Regex.Match(csp1, @"script-src[^;]+");
        scriptSrcMatch1.Success.Should().BeTrue();
        scriptSrcMatch1.Value.Should().NotContain("'unsafe-inline'");

        var nonce1 = Regex.Match(scriptSrcMatch1.Value, @"'nonce-([^']+)'").Groups[1].Value;
        var nonce2 = Regex.Match(csp2, @"'nonce-([^']+)'").Groups[1].Value;

        nonce1.Should().NotBeNullOrWhiteSpace();
        nonce2.Should().NotBeNullOrWhiteSpace();
        nonce1.Should().NotBe(nonce2, "every HTTP request must mint a fresh cryptographic CSP nonce");

        var html1 = await resp1.Content.ReadAsStringAsync();
        html1.Should().Contain($"nonce=\"{nonce1}\"");

        resp1.Headers.TryGetValues("Permissions-Policy", out var permPolicy).Should().BeTrue();
        permPolicy!.Single().Should().Contain("camera=()");
        resp1.Headers.TryGetValues("Cross-Origin-Opener-Policy", out var coop).Should().BeTrue();
        coop!.Single().Should().Be("same-origin-allow-popups");
    }

    [Fact]
    public async Task RestIntegrationApi_EnforcesApiKeyAndReturnsHealthAndBatches()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var healthResp = await client.GetAsync("/api/v1/health");
        healthResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var healthJson = JsonDocument.Parse(await healthResp.Content.ReadAsStringAsync()).RootElement;
        healthJson.GetProperty("status").GetString().Should().Be("Healthy");
        healthJson.GetProperty("version").GetString().Should().Be("1.9.0");

        var unauthorizedBatches = await client.GetAsync("/api/v1/batches");
        unauthorizedBatches.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var authorizedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/batches");
        authorizedReq.Headers.Add("X-Api-Key", TestApiKey);
        var authorizedBatches = await client.SendAsync(authorizedReq);
        authorizedBatches.StatusCode.Should().Be(HttpStatusCode.OK);
        var batchesJson = JsonDocument.Parse(await authorizedBatches.Content.ReadAsStringAsync()).RootElement;
        batchesJson.ValueKind.Should().Be(JsonValueKind.Array);
    }

    [Fact]
    public async Task LocalizationSwitcher_AndLogoutClearSiteData_WorkEndToEnd()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var initialReq = new HttpRequestMessage(HttpMethod.Get, "/Dashboard");
        initialReq.Headers.Add("X-Test-Auth", UserRole.Administrator);
        var initialResp = await client.SendAsync(initialReq);
        initialResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var initialHtml = await initialResp.Content.ReadAsStringAsync();
        initialHtml.Should().Contain("<html lang=\"en\">");
        initialHtml.Should().Contain("id=\"dssNotifPopover\"");
        initialHtml.Should().NotContain("role=\"menu\"");

        var csrfMatch = Regex.Match(
            initialHtml,
            @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""");
        csrfMatch.Success.Should().BeTrue();
        var csrfToken = csrfMatch.Groups[1].Value;

        var setLangReq = new HttpRequestMessage(HttpMethod.Post, "/Account/SetLanguage");
        setLangReq.Headers.Add("X-Test-Auth", UserRole.Administrator);
        setLangReq.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrfToken,
            ["lang"] = "vi",
            ["returnUrl"] = "/Dashboard"
        });
        var setLangResp = await client.SendAsync(setLangReq);
        setLangResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        setLangResp.Headers.TryGetValues("Set-Cookie", out var langCookies).Should().BeTrue();
        string.Join(";", langCookies!).Should().Contain("SupplierSelectionDSS.Lang=vi");

        var viReq = new HttpRequestMessage(HttpMethod.Get, "/Dashboard");
        viReq.Headers.Add("X-Test-Auth", UserRole.Administrator);
        var viResp = await client.SendAsync(viReq);
        viResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var viHtml = await viResp.Content.ReadAsStringAsync();
        viHtml.Should().Contain("<html lang=\"vi\">");
        WebUtility.HtmlDecode(viHtml).Should().Contain("Bảng điều khiển");

        var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/Account/Logout");
        logoutReq.Headers.Add("X-Test-Auth", UserRole.Administrator);
        logoutReq.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrfToken
        });
        var logoutResp = await client.SendAsync(logoutReq);
        logoutResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        logoutResp.Headers.TryGetValues("Clear-Site-Data", out var clearHeaders).Should().BeTrue();
        var clearHeader = clearHeaders!.Single();
        clearHeader.Should().Contain("\"cookies\"");
        clearHeader.Should().Contain("\"storage\"");
        clearHeader.Should().Contain("\"cache\"");
    }
}
