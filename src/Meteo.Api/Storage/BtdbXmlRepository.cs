using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace Meteo.Api.Storage;

/// <summary>
/// Data Protection keys (they encrypt the login cookies) in the server database, so sessions survive a restart and the
/// whole server state lives in one directory.
/// </summary>
public sealed class BtdbXmlRepository(MeteoDb db) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements() =>
        db.Read(tr => tr.GetRelation<IDataProtectionKeyTable>().ListById().Select(r => XElement.Parse(r.Xml)).ToList());

    public void StoreElement(XElement element, string friendlyName)
    {
        var name = string.IsNullOrEmpty(friendlyName) ? Guid.NewGuid().ToString("N") : friendlyName;
        db.Write(tr => tr.GetRelation<IDataProtectionKeyTable>().Upsert(new DataProtectionKeyRow { Name = name, Xml = element.ToString(SaveOptions.DisableFormatting) }));
    }
}
