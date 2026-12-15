using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;

namespace SupplierSelectionDSS.Infrastructure.Security;

public class SqlXmlRepository : IXmlRepository
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SqlXmlRepository> _logger;

    public SqlXmlRepository(
        IServiceScopeFactory scopeFactory,
        ILogger<SqlXmlRepository>? logger = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger ?? NullLogger<SqlXmlRepository>.Instance;
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rows = db.DataProtectionKeys
            .AsNoTracking()
            .OrderBy(k => k.KeyId)
            .Select(k => k.XmlData)
            .ToList();

        var elements = new List<XElement>(rows.Count);
        foreach (var xml in rows)
        {
            if (string.IsNullOrWhiteSpace(xml))
            {
                continue;
            }

            try
            {
                elements.Add(XElement.Parse(xml, LoadOptions.PreserveWhitespace));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Skipping malformed DataProtection XML key entry in database.");
            }
        }

        return elements.AsReadOnly();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var entity = new DataProtectionKey
        {
            FriendlyName = string.IsNullOrWhiteSpace(friendlyName)
                ? null
                : (friendlyName.Length <= 255 ? friendlyName : friendlyName[..255]),
            XmlData = element.ToString(SaveOptions.DisableFormatting),
            CreatedAtUtc = DateTime.UtcNow
        };

        db.DataProtectionKeys.Add(entity);
        db.SaveChanges();
    }
}
