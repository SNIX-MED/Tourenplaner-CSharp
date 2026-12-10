using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.Infrastructure.Services;

public interface IXmlOrderImportService
{
    List<XmlOrderImportData> LoadOrdersFromFile(string xmlFilePath, XmlImportMappingSettings? mapping = null);
    XmlOrderImportLoadResult LoadOrdersFromFileDetailed(string xmlFilePath, XmlImportMappingSettings? mapping = null);
    string CreateTemplateXml();
}

public sealed class XmlOrderImportService : IXmlOrderImportService
{
    private const string MontageArticleId = "973d1a2f-155b-11ec-8a65-40b076de1f8f";
    private const string DistributionDeliveryArticleId = "1be04ec6-080a-11ec-8a64-40b076de1f8f";

    static XmlOrderImportService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public List<XmlOrderImportData> LoadOrdersFromFile(string xmlFilePath, XmlImportMappingSettings? mapping = null)
    {
        var result = LoadOrdersFromFileDetailed(xmlFilePath, mapping);
        if (result.Errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, result.Errors));
        }

        return result.Orders;
    }

    public XmlOrderImportLoadResult LoadOrdersFromFileDetailed(string xmlFilePath, XmlImportMappingSettings? mapping = null)
    {
        if (string.IsNullOrWhiteSpace(xmlFilePath) || !File.Exists(xmlFilePath))
        {
            throw new FileNotFoundException("XML-Datei wurde nicht gefunden.", xmlFilePath);
        }

        var document = XDocument.Load(xmlFilePath);
        var result = new XmlOrderImportLoadResult();
        var effectiveMapping = (mapping ?? XmlImportMappingSettings.CreateDefault()).WithDefaults();

        if (!document.Descendants(effectiveMapping.OrderRecordElement).Any())
        {
            if (document.Descendants("beleg").Any())
            {
                effectiveMapping = CreateBelegExportMapping(effectiveMapping);
            }
            else if (document.Descendants(XmlImportMappingSettings.LegacyOrderRecordElement).Any())
            {
                effectiveMapping = CreateLegacyMapping(effectiveMapping);
            }
        }

        var addressElements = document.Descendants(effectiveMapping.AddressRecordElement).ToList();
        var orderElements = document.Descendants(effectiveMapping.OrderRecordElement).ToList();
        var productElements = document.Descendants(effectiveMapping.ProductRecordElement).ToList();

        var addressesById = addressElements
            .Select(x => new
            {
                Element = x,
                Id = ReadString(x, effectiveMapping.AddressId)
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.OrdinalIgnoreCase);

        var productsByOrderId = productElements
            .Select(x => new
            {
                Element = x,
                OrderId = ReadString(x, effectiveMapping.ProductOrderId)
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.OrderId))
            .GroupBy(x => x.OrderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Select(y => y.Element).ToList(), StringComparer.OrdinalIgnoreCase);

        result.TotalOrderElements = orderElements.Count;
        if (orderElements.Count == 0)
        {
            result.Errors.Add($"Keine <{effectiveMapping.OrderRecordElement}>-Elemente in der XML-Datei gefunden.");
            return result;
        }

        for (var index = 0; index < orderElements.Count; index++)
        {
            var orderElement = orderElements[index];
            try
            {
                var orderNumber = ReadString(orderElement, effectiveMapping.OrderNumber);
                var orderDate = ReadNullableDate(orderElement, effectiveMapping.OrderDate);
                if (!orderDate.HasValue)
                {
                    var orderLabel = string.IsNullOrWhiteSpace(orderNumber) ? $"#{index + 1}" : orderNumber;
                    result.Errors.Add($"Auftrag {orderLabel}: Auftragsdatum im XML-Feld '{effectiveMapping.OrderDate}' fehlt oder ist ungültig.");
                    continue;
                }

                var explicitDeliveryCondition = ReadString(orderElement, effectiveMapping.OrderDeliveryCondition, string.Empty);
                var prepaymentStatus = ResolvePrepaymentStatus(
                    ReadString(orderElement, effectiveMapping.OrderPrepaymentStatus, string.Empty),
                    ReadString(orderElement, effectiveMapping.OrderPaymentTerms));
                var order = new XmlOrderImportData
                {
                    AuftragNr = orderNumber,
                    Typ = ReadString(orderElement, effectiveMapping.OrderType),
                    AuftragsDatum = orderDate.Value,
                    Archiviert = ReadBool(orderElement, effectiveMapping.OrderArchived),
                    Gesperrt = ReadBool(orderElement, effectiveMapping.OrderLocked),
                    Lieferdatum = ReadNullableDate(orderElement, effectiveMapping.OrderDeliveryDate),
                    Lieferdatum2 = ReadDeliveryPeriod(orderElement, effectiveMapping.OrderDeliveryPeriod),
                    LieferungKannFrueherErfolgen = ReadBool(orderElement, effectiveMapping.OrderDeliveryCanOccurEarlier),
                    Lieferzeit = ReadString(orderElement, effectiveMapping.OrderDeliveryTime),
                    KundeKontaktperson = ReadString(orderElement, effectiveMapping.OrderContactPerson),
                    LieferKontaktperson = ReadString(orderElement, effectiveMapping.OrderDeliveryContactPerson),
                    IstVorauszahlung = prepaymentStatus.IsOpen,
                    IstVorauszahlungBezahlt = prepaymentStatus.IsPaid,
                    Notiz = ReadString(orderElement, effectiveMapping.OrderNote)
                };

                var customerAddressId = ReadString(orderElement, effectiveMapping.OrderAddressId);
                order.KundeAdressNummer = ResolveAddressNumber(
                    orderElement,
                    effectiveMapping.OrderAddressNumber,
                    customerAddressId);
                if (addressesById.TryGetValue(customerAddressId, out var customerAddressElement))
                {
                    ApplyAddress(order, customerAddressElement, effectiveMapping, isDeliveryAddress: false);
                }

                var hasDeliveryAddress = false;
                var deliveryAddressId = ReadString(orderElement, effectiveMapping.OrderDeliveryAddressId);
                order.LieferAdressNummer = ResolveAddressNumber(
                    orderElement,
                    effectiveMapping.OrderDeliveryAddressNumber,
                    deliveryAddressId);
                if (addressesById.TryGetValue(deliveryAddressId, out var deliveryAddressElement))
                {
                    ApplyAddress(order, deliveryAddressElement, effectiveMapping, isDeliveryAddress: true);
                    hasDeliveryAddress = HasDeliveryAddress(order);
                }
                else if (string.Equals(effectiveMapping.OrderRecordElement, "beleg", StringComparison.OrdinalIgnoreCase))
                {
                    var hasOrderAddress = ApplyExportAddressLine(order, ReadString(orderElement, "adresszeile"));
                    if (!hasOrderAddress)
                    {
                        var orderAddressBlock = ReadString(orderElement, effectiveMapping.OrderBillingAddressBlock);
                        if (string.IsNullOrWhiteSpace(orderAddressBlock) &&
                            !effectiveMapping.OrderBillingAddressBlock.Equals("adresskopfrechnung", StringComparison.OrdinalIgnoreCase))
                        {
                            orderAddressBlock = ReadString(orderElement, "adresskopfrechnung");
                        }

                        ApplyExportAddressBlock(order, orderAddressBlock, isDeliveryAddress: false);
                    }
                    hasDeliveryAddress = ApplyExportAddressBlock(order, ReadString(orderElement, effectiveMapping.OrderDeliveryAddressBlock),
                        isDeliveryAddress: true, addressLine: ReadString(orderElement, "adresszeilelieferung"));
                }

                var orderId = ReadString(orderElement, effectiveMapping.OrderId);
                if (!string.IsNullOrWhiteSpace(orderId) &&
                    productsByOrderId.TryGetValue(orderId, out var matchedProducts))
                {
                    var deliveryConditionResult = DetermineOrderDeliveryCondition(matchedProducts, explicitDeliveryCondition, effectiveMapping);
                    order.Lieferbedingung = deliveryConditionResult.Label;
                    // Use the same classification as the rest of the application, including
                    // legacy labels such as Fracht_m_vert. Keep unrelated delivery types untouched.
                    if (DeliveryMethodExtensions.RequiresMapPin(order.Lieferbedingung))
                    {
                        var montageSelected = HasSelectedProductMontage(matchedProducts, effectiveMapping, out var conflictingMontage);
                        if (conflictingMontage)
                        {
                            AddWarning(result, order, index, "widersprüchliche Montage-/Verankerungsauswahl im Produkt-Zusatztext. Bitte Lieferart prüfen.");
                        }
                        else if (montageSelected)
                        {
                            order.Lieferbedingung = DeliveryMethodExtensions.MitVerteilungMontage;
                        }
                    }
                    if (!deliveryConditionResult.WasRecognized)
                    {
                        AddWarning(result, order, index, "keine Lieferart erkannt. Es wird Selbstabholung verwendet.");
                    }

                    var logicalProductIndex = 0;
                    var hasProductWithoutWeight = false;
                    for (var productIndex = 0; productIndex < matchedProducts.Count; productIndex++)
                    {
                        var productElement = matchedProducts[productIndex];
                        if (ShouldSkipProductPosition(productElement, effectiveMapping))
                        {
                            continue;
                        }

                        var hasWeight = TryReadDecimal(productElement, effectiveMapping.ProductWeight, out var productWeight);
                        hasProductWithoutWeight |= !hasWeight;
                        logicalProductIndex++;
                        order.Produkte.Add(new XmlOrderProductData
                        {
                            PosNummer = logicalProductIndex,
                            ArtikelNummer = ReadString(productElement, effectiveMapping.ProductArticleNumber),
                            Bezeichnung = ReadString(productElement, effectiveMapping.ProductDescription),
                            Lieferant = ReadSupplierName(productElement, effectiveMapping.ProductSupplier),
                            Lieferzeit = ReadString(productElement, effectiveMapping.OrderDeliveryTime),
                            Menge = ReadDecimal(productElement, effectiveMapping.ProductQuantity),
                            Gewicht = productWeight,
                            Bruttogewicht = 0m
                        });
                    }

                    if (hasProductWithoutWeight)
                    {
                        AddWarning(result, order, index, "mindestens eine Produktposition ohne Gewichtsangabe.");
                    }
                }
                else
                {
                    order.Lieferbedingung = ResolveExplicitDeliveryCondition(explicitDeliveryCondition);
                    if (string.Equals(order.Lieferbedingung, DeliveryMethodExtensions.SelbstabholungLabel, StringComparison.OrdinalIgnoreCase) &&
                        string.IsNullOrWhiteSpace(explicitDeliveryCondition))
                    {
                        AddWarning(result, order, index, "keine Lieferart erkannt. Es wird Selbstabholung verwendet.");
                    }

                    AddWarning(result, order, index, "keine Produktpositionen zum Auftrag gefunden.");
                }

                if (string.IsNullOrWhiteSpace(order.AuftragNr))
                {
                    result.Errors.Add($"Auftrag #{index + 1}: AuftragNr fehlt.");
                    continue;
                }

                if (!hasDeliveryAddress && RequiresDeliveryAddress(order.Lieferbedingung))
                {
                    AddWarning(result, order, index, "keine Lieferadresse gefunden.");
                }

                result.Orders.Add(order);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"Auftrag #{index + 1}: {ex.Message}");
            }
        }

        return result;
    }

    public string CreateTemplateXml()
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "Windows-1252", null),
            new XElement("belege",
                new XElement("beleg",
                    new XElement("ident", "6c2752b7-9720-5f72-8445-16b5c8693835"),
                    new XElement("typ", "SALES"),
                    new XElement("kopf", "A-10001"),
                    new XElement("datum", "28.05.2026 00:00:00"),
                    new XElement("adressid", "0000101"),
                    new XElement("firma", "0000101"),
                    new XElement("Standort", "0000202"),
                    new XElement("notiz", "Musterdatensatz"),
                    new XElement("sperre", "False"),
                    new XElement("lieferdatum", "29.05.2026 00:00:00"),
                    new XElement("lieferdatumfrüher", "False"),
                    new XElement("archiv", "False"),
                    new XElement("zahlkondition", "Vorkasse"),
                    new XElement("adresskopfrechnung", "Muster AG\nMusterstrasse 10\n8000 Zürich"),
                    new XElement("adresskopflieferung", "Empfänger GmbH\nLieferweg 5\n9000 St. Gallen"),
                    new XElement("versandart", "Post"),
                    new XElement("positionen",
                        new XElement("position",
                            new XElement("ident", "6c2752b7-9720-5f72-8445-16b5c8693836"),
                            new XElement("kopfid", "6c2752b7-9720-5f72-8445-16b5c8693835"),
                            new XElement("menge", "2"),
                            new XElement("bezeichnung", "Produkt A"),
                            new XElement("gewicht", "10.5"),
                            new XElement("artikel", "PRODUKT-A")),
                        new XElement("position",
                            new XElement("ident", "6c2752b7-9720-5f72-8445-16b5c8693837"),
                            new XElement("kopfid", "6c2752b7-9720-5f72-8445-16b5c8693835"),
                            new XElement("menge", "1"),
                            new XElement("bezeichnung", "Frachtposition"),
                            new XElement("gewicht", "0"),
                            new XElement("artikel", "FRACHT-M-VERT"))))));

        return doc.ToString();
    }

    private static void ApplyAddress(
        XmlOrderImportData order,
        XElement addressElement,
        XmlImportMappingSettings mapping,
        bool isDeliveryAddress)
    {
        if (isDeliveryAddress)
        {
            order.LieferFirma = ReadString(addressElement, mapping.AddressCompany);
            order.LieferNachname = ReadString(addressElement, mapping.AddressLastName);
            order.LieferVorname = ReadString(addressElement, mapping.AddressFirstName);
            order.LieferStrasse = ReadString(addressElement, mapping.AddressStreet);
            order.LieferHausnummer = ReadString(addressElement, mapping.AddressHouseNumber);
            order.LieferPLZ = ReadString(addressElement, mapping.AddressPostalCode);
            order.LieferOrt = ReadString(addressElement, mapping.AddressCity);
            order.LieferLand = ReadString(addressElement, mapping.AddressCountry);
            order.LieferEmail = ReadString(addressElement, mapping.AddressEmail);
            order.LieferTelefon = ReadString(addressElement, mapping.AddressPhone);
            order.LieferKontaktperson = ResolvePreferredText(ReadString(addressElement, mapping.AddressContactPerson), order.LieferKontaktperson);
            return;
        }

        order.KundeFirma = ReadString(addressElement, mapping.AddressCompany);
        order.KundeNachname = ReadString(addressElement, mapping.AddressLastName);
        order.KundeVorname = ReadString(addressElement, mapping.AddressFirstName);
        order.KundeStrasse = ReadString(addressElement, mapping.AddressStreet);
        order.KundeHausnummer = ReadString(addressElement, mapping.AddressHouseNumber);
        order.KundePLZ = ReadString(addressElement, mapping.AddressPostalCode);
        order.KundeOrt = ReadString(addressElement, mapping.AddressCity);
        order.KundeLand = ReadString(addressElement, mapping.AddressCountry);
        order.KundeEmail = ReadString(addressElement, mapping.AddressEmail);
        order.KundeTelefon = ReadString(addressElement, mapping.AddressPhone);
        order.KundeKontaktperson = ResolvePreferredText(ReadString(addressElement, mapping.AddressContactPerson), order.KundeKontaktperson);
    }

    private static XmlImportMappingSettings CreateBelegExportMapping(XmlImportMappingSettings sourceMapping) => new()
    {
        OrderRecordElement = "beleg",
        ProductRecordElement = "position",
        OrderId = "ident",
        OrderNumber = "kopf",
        OrderType = "typ",
        OrderDate = "datum",
        OrderDeliveryCondition = "versandart",
        OrderDeliveryDate = "lieferdatum",
        OrderDeliveryPeriod = sourceMapping.OrderDeliveryPeriod,
        OrderDeliveryCanOccurEarlier = "lieferdatumfrüher",
        OrderDeliveryTime = sourceMapping.OrderDeliveryTime,
        OrderPaymentTerms = "zahlkondition",
        OrderArchived = "archiv",
        OrderLocked = "sperre",
        OrderNote = "notiz",
        ProductOrderId = "kopfid",
        ProductArticleNumber = "artikel",
        ProductDescription = "bezeichnung",
        ProductQuantity = "menge",
        ProductWeight = "gewicht",
        ProductPositionCode = "poscode",
        OrderAddressNumber = sourceMapping.OrderAddressNumber,
        OrderDeliveryAddressNumber = sourceMapping.OrderDeliveryAddressNumber,
        OrderContactPerson = sourceMapping.OrderContactPerson,
        OrderDeliveryContactPerson = sourceMapping.OrderDeliveryContactPerson,
        OrderBillingAddressBlock = ResolveBelegOrderAddressBlock(sourceMapping.OrderBillingAddressBlock),
        OrderDeliveryAddressBlock = sourceMapping.OrderDeliveryAddressBlock,
        ExcludedProductArticleNumbers = sourceMapping.ExcludedProductArticleNumbers,
        ExcludedProductDescriptions = sourceMapping.ExcludedProductDescriptions,
        ExcludedProductPositionCodes = sourceMapping.ExcludedProductPositionCodes,
        DeliveryTypeFreiBordsteinkanteArticleNumbers = sourceMapping.DeliveryTypeFreiBordsteinkanteArticleNumbers,
        DeliveryTypeMitVerteilungArticleNumbers = sourceMapping.DeliveryTypeMitVerteilungArticleNumbers,
        DeliveryTypeMitVerteilungMontageArticleNumbers = sourceMapping.DeliveryTypeMitVerteilungMontageArticleNumbers,
        DeliveryTypeSpediteurArticleNumbers = sourceMapping.DeliveryTypeSpediteurArticleNumbers,
        DeliveryTypePostArticleNumbers = sourceMapping.DeliveryTypePostArticleNumbers,
        DeliveryTypeTresorBordsteinArticleNumbers = sourceMapping.DeliveryTypeTresorBordsteinArticleNumbers,
        DeliveryTypeTresorVerwendungArticleNumbers = sourceMapping.DeliveryTypeTresorVerwendungArticleNumbers,
        DeliveryTypeSelbstabholungArticleNumbers = sourceMapping.DeliveryTypeSelbstabholungArticleNumbers
    };

    private static XmlImportMappingSettings CreateLegacyMapping(XmlImportMappingSettings sourceMapping) => new()
    {
        AddressRecordElement = XmlImportMappingSettings.LegacyAddressRecordElement,
        OrderRecordElement = XmlImportMappingSettings.LegacyOrderRecordElement,
        ProductRecordElement = XmlImportMappingSettings.LegacyProductRecordElement,
        AddressId = XmlImportMappingSettings.LegacyAddressId,
        AddressCompany = XmlImportMappingSettings.LegacyAddressCompany,
        AddressLastName = XmlImportMappingSettings.LegacyAddressLastName,
        AddressFirstName = XmlImportMappingSettings.LegacyAddressFirstName,
        AddressStreet = XmlImportMappingSettings.LegacyAddressStreet,
        AddressHouseNumber = XmlImportMappingSettings.LegacyAddressHouseNumber,
        AddressPostalCode = XmlImportMappingSettings.LegacyAddressPostalCode,
        AddressCity = XmlImportMappingSettings.LegacyAddressCity,
        AddressCountry = XmlImportMappingSettings.LegacyAddressCountry,
        AddressEmail = XmlImportMappingSettings.LegacyAddressEmail,
        AddressPhone = XmlImportMappingSettings.LegacyAddressPhone,
        AddressContactPerson = XmlImportMappingSettings.LegacyAddressContactPerson,
        OrderId = XmlImportMappingSettings.LegacyOrderId,
        OrderNumber = XmlImportMappingSettings.LegacyOrderNumber,
        OrderType = XmlImportMappingSettings.LegacyOrderType,
        OrderDate = XmlImportMappingSettings.LegacyOrderDate,
        OrderAddressId = XmlImportMappingSettings.LegacyOrderAddressId,
        OrderDeliveryAddressId = XmlImportMappingSettings.LegacyOrderDeliveryAddressId,
        OrderAddressNumber = sourceMapping.OrderAddressNumber,
        OrderDeliveryAddressNumber = sourceMapping.OrderDeliveryAddressNumber,
        OrderContactPerson = sourceMapping.OrderContactPerson,
        OrderDeliveryContactPerson = sourceMapping.OrderDeliveryContactPerson,
        OrderDeliveryCondition = XmlImportMappingSettings.LegacyOrderDeliveryCondition,
        OrderDeliveryDate = XmlImportMappingSettings.LegacyOrderDeliveryDate,
        OrderDeliveryPeriod = sourceMapping.OrderDeliveryPeriod,
        OrderDeliveryCanOccurEarlier = XmlImportMappingSettings.LegacyOrderDeliveryCanOccurEarlier,
        OrderDeliveryTime = sourceMapping.OrderDeliveryTime,
        OrderPaymentTerms = sourceMapping.OrderPaymentTerms,
        OrderArchived = XmlImportMappingSettings.LegacyOrderArchived,
        OrderLocked = XmlImportMappingSettings.LegacyOrderLocked,
        OrderNote = XmlImportMappingSettings.LegacyOrderNote,
        ProductOrderId = XmlImportMappingSettings.LegacyProductOrderId,
        ProductArticleNumber = XmlImportMappingSettings.LegacyProductArticleNumber,
        ProductDescription = XmlImportMappingSettings.LegacyProductDescription,
        ProductQuantity = XmlImportMappingSettings.LegacyProductQuantity,
        ProductWeight = XmlImportMappingSettings.LegacyProductWeight,
        ProductPositionCode = sourceMapping.ProductPositionCode,
        ExcludedProductArticleNumbers = sourceMapping.ExcludedProductArticleNumbers,
        ExcludedProductDescriptions = sourceMapping.ExcludedProductDescriptions,
        ExcludedProductPositionCodes = sourceMapping.ExcludedProductPositionCodes,
        DeliveryTypeFreiBordsteinkanteArticleNumbers = sourceMapping.DeliveryTypeFreiBordsteinkanteArticleNumbers,
        DeliveryTypeMitVerteilungArticleNumbers = sourceMapping.DeliveryTypeMitVerteilungArticleNumbers,
        DeliveryTypeMitVerteilungMontageArticleNumbers = sourceMapping.DeliveryTypeMitVerteilungMontageArticleNumbers,
        DeliveryTypeSpediteurArticleNumbers = sourceMapping.DeliveryTypeSpediteurArticleNumbers,
        DeliveryTypePostArticleNumbers = sourceMapping.DeliveryTypePostArticleNumbers,
        DeliveryTypeTresorBordsteinArticleNumbers = sourceMapping.DeliveryTypeTresorBordsteinArticleNumbers,
        DeliveryTypeTresorVerwendungArticleNumbers = sourceMapping.DeliveryTypeTresorVerwendungArticleNumbers,
        DeliveryTypeSelbstabholungArticleNumbers = sourceMapping.DeliveryTypeSelbstabholungArticleNumbers
    };

    // Only explicit option values count. Descriptive prose and delivery-service positions
    // must not turn an order into a montage delivery.
    private static bool HasSelectedProductMontage(
        IReadOnlyList<XElement> products, XmlImportMappingSettings mapping, out bool conflicting)
    {
        conflicting = false;
        var selected = false;
        foreach (var product in products.Where(product => !ShouldSkipProductPosition(product, mapping)))
        {
            var text = ReadString(product, "zusatztext");
            text = Regex.Replace(text, @"<\s*(?:br\s*/?|/p|/div)\s*>", "\n", RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", " "));
            selected |= text.Split('\n').Any(line => string.Equals(
                Regex.Replace(line, @"\s+", " ").Trim(), "Montagezuschlag pro Regal", StringComparison.OrdinalIgnoreCase));
            var choices = Regex.Matches(text,
                @"(?:^|[\r\n])\s*(?<field>(?:Montagezuschlag\s+pro\s+Regal|Montage|Wandmontage|Verankerung)\b[^:\r\n]*):\s*(?<value>[^\r\n]*)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var valuesByField = new Dictionary<string, HashSet<bool>>(StringComparer.OrdinalIgnoreCase);
            foreach (Match choice in choices)
            {
                var value = Regex.Replace(choice.Groups["value"].Value, @"\s+", " ").Trim();
                var positive = Regex.IsMatch(value, @"^(?:mit (?:Montage|Wandmontage|Verankerung)|(?:mit )?Montagezuschlag pro Regal)(?=$|\s|[+(.,;])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var negative = Regex.IsMatch(value, @"^ohne (?:Montage|Wandmontage|Verankerung|Montagezuschlag pro Regal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!positive && !negative) continue;
                var field = Regex.Replace(choice.Groups["field"].Value, @"\s+", " ").Trim();
                if (!valuesByField.TryGetValue(field, out var values))
                {
                    values = new HashSet<bool>();
                    valuesByField.Add(field, values);
                }
                values.Add(positive);
                selected |= positive;
                conflicting |= values.Count > 1;
            }
        }
        return selected;
    }

    private static DeliveryConditionResult DetermineOrderDeliveryCondition(
        IReadOnlyList<XElement> matchedProducts,
        string explicitDeliveryCondition,
        XmlImportMappingSettings mapping)
    {
        var productDeliveryCondition = ParseDeliveryConditionFromProductArticleNumbers(matchedProducts, mapping);
        if (!string.IsNullOrWhiteSpace(productDeliveryCondition))
        {
            return new DeliveryConditionResult(productDeliveryCondition, true);
        }

        if (!string.IsNullOrWhiteSpace(explicitDeliveryCondition))
        {
            return new DeliveryConditionResult(explicitDeliveryCondition.Trim(), true);
        }

        return new DeliveryConditionResult(DeliveryMethodExtensions.SelbstabholungLabel, false);
    }

    private static string ResolveExplicitDeliveryCondition(string explicitDeliveryCondition)
    {
        return !string.IsNullOrWhiteSpace(explicitDeliveryCondition)
            ? explicitDeliveryCondition.Trim()
            : DeliveryMethodExtensions.SelbstabholungLabel;
    }

    private static PrepaymentStatus ResolvePrepaymentStatus(string? status, string? paymentTerms)
    {
        var normalizedStatus = (status ?? string.Empty).Trim();
        if (normalizedStatus.Equals("Offen", StringComparison.OrdinalIgnoreCase)) return new(true, false);
        if (normalizedStatus.Equals("OK", StringComparison.OrdinalIgnoreCase)) return new(false, true);
        if (normalizedStatus.Equals("-", StringComparison.Ordinal)) return new(false, false);

        var normalizedPaymentTerms = (paymentTerms ?? string.Empty).Trim();
        var isPrepayment = normalizedPaymentTerms.Equals("Vorkasse", StringComparison.OrdinalIgnoreCase) ||
                           normalizedPaymentTerms.Equals("Vorauskasse", StringComparison.OrdinalIgnoreCase) ||
                           normalizedPaymentTerms.Equals("Vorauszahlung", StringComparison.OrdinalIgnoreCase);
        return new(isPrepayment, false);
    }

    private static string ResolveAddressNumber(XElement orderElement, string fieldName, string fallback)
    {
        var explicitValue = ReadString(orderElement, fieldName, string.Empty);
        if (string.IsNullOrWhiteSpace(explicitValue) && !string.IsNullOrWhiteSpace(fieldName))
        {
            explicitValue = orderElement.Elements()
                .FirstOrDefault(element => string.Equals(
                    element.Name.LocalName,
                    fieldName.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                ?.Value
                .Trim() ?? string.Empty;
        }

        return ExtractTrailingAddressNumber(!string.IsNullOrWhiteSpace(explicitValue)
            ? explicitValue
            : fallback);
    }

    private static string ExtractTrailingAddressNumber(string? value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        var segments = normalized
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length == 0
            ? normalized
            : segments[^1].Trim();
    }

    private static string? ParseDeliveryConditionFromProductArticleNumbers(
        IReadOnlyList<XElement> matchedProducts,
        XmlImportMappingSettings mapping)
    {
        if (HasMontageAndDistributionDeliveryMarkers(matchedProducts, mapping))
        {
            return DeliveryMethodExtensions.MitVerteilungMontage;
        }

        var rules = GetDeliveryTypeRules(mapping);
        if (rules.Count == 0)
        {
            return null;
        }

        var matchedRules = new List<DeliveryTypeRule>();
        foreach (var productElement in matchedProducts)
        {
            var productArticleNumber = GetDeliveryTypeMatchArticleNumber(productElement, mapping);
            if (string.IsNullOrWhiteSpace(productArticleNumber))
            {
                continue;
            }

            foreach (var rule in rules)
            {
                if (rule.MatchValues.Contains(productArticleNumber))
                {
                    matchedRules.Add(rule);
                }
            }
        }

        if (matchedRules.Count == 0)
        {
            return null;
        }

        return matchedRules
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .First().Label;
    }

    private static string GetDeliveryTypeMatchArticleNumber(XElement productElement, XmlImportMappingSettings mapping)
    {
        return NormalizeDeliveryTypeArticleNumber(ReadString(productElement, mapping.ProductArticleNumber));
    }

    private static IReadOnlyList<DeliveryTypeRule> GetDeliveryTypeRules(XmlImportMappingSettings mapping)
    {
        return new List<DeliveryTypeRule>
        {
            new(DeliveryMethodExtensions.MitVerteilungMontage, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeMitVerteilungMontageArticleNumbers, DeliveryMethodExtensions.MitVerteilungMontage), 900),
            new(DeliveryMethodExtensions.MitVerteilung, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeMitVerteilungArticleNumbers, DeliveryMethodExtensions.MitVerteilung), 500),
            new(DeliveryMethodExtensions.FreiBordsteinkante, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeFreiBordsteinkanteArticleNumbers, DeliveryMethodExtensions.FreiBordsteinkante), 400),
            new(DeliveryMethodExtensions.Spediteur, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeSpediteurArticleNumbers, DeliveryMethodExtensions.Spediteur), 700),
            new(DeliveryMethodExtensions.Post, CreateDeliveryTypeMatchValues(mapping.DeliveryTypePostArticleNumbers, DeliveryMethodExtensions.Post), 700),
            new(DeliveryMethodExtensions.TresorBordstein, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeTresorBordsteinArticleNumbers, DeliveryMethodExtensions.TresorBordstein), 700),
            new(DeliveryMethodExtensions.TresorVerwendung, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeTresorVerwendungArticleNumbers, DeliveryMethodExtensions.TresorVerwendung), 700),
            new(DeliveryMethodExtensions.SelbstabholungLabel, CreateDeliveryTypeMatchValues(mapping.DeliveryTypeSelbstabholungArticleNumbers, DeliveryMethodExtensions.SelbstabholungLabel), 300)
        };
    }

    private static IReadOnlySet<string> CreateDeliveryTypeMatchValues(string? articleNumbers, string deliveryTypeLabel)
    {
        var values = new HashSet<string>(ParseDelimitedDeliveryTypeArticleNumbers(articleNumbers), StringComparer.OrdinalIgnoreCase)
        {
            NormalizeDeliveryTypeArticleNumber(deliveryTypeLabel)
        };

        return values;
    }

    private static IReadOnlySet<string> ParseDelimitedDeliveryTypeArticleNumbers(string? articleNumbers)
    {
        return (articleNumbers ?? string.Empty)
            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeDeliveryTypeArticleNumber)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsDeliveryTypeMarker(XElement productElement, XmlImportMappingSettings mapping)
    {
        if (IsMontageOrDistributionDeliveryMarker(productElement))
        {
            return true;
        }

        var productArticleNumber = GetDeliveryTypeMatchArticleNumber(productElement, mapping);
        return !string.IsNullOrWhiteSpace(productArticleNumber) &&
               GetDeliveryTypeRules(mapping).Any(rule => rule.MatchValues.Contains(productArticleNumber));
    }

    private static bool HasMontageAndDistributionDeliveryMarkers(IReadOnlyList<XElement> productElements, XmlImportMappingSettings mapping)
    {
        var articleIds = productElements
            .Select(ReadExportArticleId)
            .Where(articleId => !string.IsNullOrWhiteSpace(articleId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var curbsideArticleNumbers = CreateDeliveryTypeMatchValues(
            mapping.DeliveryTypeFreiBordsteinkanteArticleNumbers, DeliveryMethodExtensions.FreiBordsteinkante);
        return articleIds.Contains(MontageArticleId) &&
               (articleIds.Contains(DistributionDeliveryArticleId) ||
                productElements.Any(product => curbsideArticleNumbers.Contains(GetDeliveryTypeMatchArticleNumber(product, mapping))));
    }

    private static bool IsMontageOrDistributionDeliveryMarker(XElement productElement)
    {
        var articleId = ReadExportArticleId(productElement);
        return string.Equals(articleId, MontageArticleId, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(articleId, DistributionDeliveryArticleId, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadExportArticleId(XElement productElement)
    {
        return NormalizeDeliveryTypeArticleNumber(ReadString(productElement, "artikelid"));
    }

    private static bool ShouldSkipProductPosition(XElement productElement, XmlImportMappingSettings mapping)
    {
        if (IsDeliveryTypeMarker(productElement, mapping))
        {
            return true;
        }

        var positionCode = NormalizeProductExclusionValue(ReadString(productElement, mapping.ProductPositionCode));
        if (!string.IsNullOrWhiteSpace(positionCode) &&
            ParseDelimitedProductExclusionValues(mapping.ExcludedProductPositionCodes).Contains(positionCode))
        {
            return true;
        }

        var articleNumber = NormalizeProductExclusionValue(ReadString(productElement, mapping.ProductArticleNumber));
        if (!string.IsNullOrWhiteSpace(articleNumber) &&
            ParseDelimitedProductExclusionValues(mapping.ExcludedProductArticleNumbers).Contains(articleNumber))
        {
            return true;
        }

        var description = NormalizeProductExclusionValue(ReadString(productElement, mapping.ProductDescription));
        return !string.IsNullOrWhiteSpace(description) &&
               ParseDelimitedProductExclusionValues(mapping.ExcludedProductDescriptions)
                   .Any(pattern => description.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDeliveryTypeArticleNumber(string? value)
    {
        return (value ?? string.Empty).Trim();
    }

    private static IReadOnlySet<string> ParseDelimitedProductExclusionValues(string? values)
    {
        return (values ?? string.Empty)
            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeProductExclusionValue)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string NormalizeProductExclusionValue(string? value)
    {
        return (value ?? string.Empty).Trim();
    }

    private sealed record DeliveryConditionResult(string Label, bool WasRecognized);

    private sealed record DeliveryTypeRule(string Label, IReadOnlySet<string> MatchValues, int Priority);

    private static bool ApplyExportAddressLine(XmlOrderImportData order, string value)
    {
        var parts = (value ?? string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 4)
        {
            return false;
        }

        var street = parts[^3];
        var postalCity = parts[^2];
        if (postalCity.StartsWith("CH-", StringComparison.OrdinalIgnoreCase))
        {
            postalCity = postalCity[3..].TrimStart();
        }

        var postalParts = postalCity.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        order.KundeFirma = parts[0];
        order.KundeStrasse = street;
        order.KundePLZ = postalParts.ElementAtOrDefault(0) ?? string.Empty;
        order.KundeOrt = postalParts.ElementAtOrDefault(1) ?? string.Empty;
        order.KundeAdressNummer = parts[^1];
        return HasCustomerAddress(order);
    }

    private static bool ApplyExportAddressBlock(XmlOrderImportData order, string value, bool isDeliveryAddress, string? addressLine = null)
    {
        var lines = (value ?? string.Empty).Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return false;
        var streetCandidate = lines.Length >= 2 ? lines[^2] : string.Empty;
        // ERP address lines explicitly separate the recipient, destination and postal/city fields.
        // A destination such as "Betriebszentrum Parkhaus A" does not need a house number.
        var addressParts = (addressLine ?? string.Empty).Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var postalCity = lines[^1];
        // Only the destination directly before the matching postal/city field is evidence.
        // Earlier fields can contain contact names; custom mappings can select another block.
        var postalIndex = addressParts.Length >= 4 ? addressParts.Length - 2 : addressParts.Length - 1;
        var linePostalCity = postalIndex >= 0 ? addressParts[postalIndex] : string.Empty;
        if (linePostalCity.StartsWith("CH-", StringComparison.OrdinalIgnoreCase))
            linePostalCity = linePostalCity[3..].TrimStart();
        var hasExplicitDestination = postalIndex >= 2
            && string.Equals(linePostalCity, postalCity, StringComparison.OrdinalIgnoreCase)
            && string.Equals(addressParts[postalIndex - 1], streetCandidate, StringComparison.OrdinalIgnoreCase);
        var hasStreet = streetCandidate.Any(char.IsDigit) || hasExplicitDestination;
        var parsed = ParseExportAddressBlock(lines, hasStreet);
        var street = hasStreet ? streetCandidate : string.Empty;
        var postalParts = postalCity.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (isDeliveryAddress)
        {
            order.LieferFirma = parsed.Name;
            order.LieferKontaktperson = ResolvePreferredText(order.LieferKontaktperson, parsed.ContactPerson);
            order.LieferStrasse = street; order.LieferPLZ = postalParts.ElementAtOrDefault(0) ?? string.Empty; order.LieferOrt = postalParts.ElementAtOrDefault(1) ?? string.Empty;
        }
        else
        {
            order.KundeFirma = parsed.Name;
            order.KundeKontaktperson = ResolvePreferredText(order.KundeKontaktperson, parsed.ContactPerson);
            order.KundeStrasse = street; order.KundePLZ = postalParts.ElementAtOrDefault(0) ?? string.Empty; order.KundeOrt = postalParts.ElementAtOrDefault(1) ?? string.Empty;
        }

        return isDeliveryAddress ? HasDeliveryAddress(order) : HasCustomerAddress(order);
    }

    private static ExportAddressBlock ParseExportAddressBlock(IReadOnlyList<string> lines, bool hasStreet)
    {
        if (lines.Count >= 4 && IsSalutation(lines[0]))
        {
            var nameAfterSalutation = lines[1].Trim();
            var addressLines = hasStreet ? 2 : 1;
            var additionalContact = string.Join(' ', lines.Skip(2).Take(Math.Max(0, lines.Count - addressLines - 2)));
            return new ExportAddressBlock(nameAfterSalutation, additionalContact);
        }

        var name = lines.Count > 0 ? lines[0] : string.Empty;
        var addressLineCount = hasStreet ? 2 : 1;
        var contactPerson = lines.Count > addressLineCount + 1
            ? string.Join(' ', lines.Skip(1).Take(lines.Count - addressLineCount - 1))
            : string.Empty;

        return new ExportAddressBlock(name.Trim(), contactPerson.Trim());
    }

    private static string ResolveBelegOrderAddressBlock(string? configuredBlock)
    {
        var normalized = (configuredBlock ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(normalized) ||
               normalized.Equals("adresskopfrechnung", StringComparison.OrdinalIgnoreCase)
            ? XmlImportMappingSettings.DefaultOrderBillingAddressBlock
            : normalized;
    }

    private static bool IsSalutation(string value)
    {
        var normalized = (value ?? string.Empty).Trim().TrimEnd('.');
        return normalized.Equals("Herr", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("Frau", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolvePreferredText(string? primary, string? fallback)
    {
        var normalizedPrimary = (primary ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(normalizedPrimary)
            ? (fallback ?? string.Empty).Trim()
            : normalizedPrimary;
    }

    private static bool HasDeliveryAddress(XmlOrderImportData order)
    {
        return HasAnyValue(
            order.LieferFirma,
            order.LieferNachname,
            order.LieferVorname,
            order.LieferStrasse,
            order.LieferPLZ,
            order.LieferOrt);
    }

    private static bool RequiresDeliveryAddress(string? deliveryCondition)
    {
        return !string.Equals(
            DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(deliveryCondition),
            DeliveryMethodExtensions.SelbstabholungLabel,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasCustomerAddress(XmlOrderImportData order)
    {
        return HasAnyValue(
            order.KundeFirma,
            order.KundeNachname,
            order.KundeVorname,
            order.KundeStrasse,
            order.KundePLZ,
            order.KundeOrt);
    }

    private static bool HasAnyValue(params string?[] values)
    {
        return values.Any(x => !string.IsNullOrWhiteSpace(x));
    }

    private static void AddWarning(XmlOrderImportLoadResult result, XmlOrderImportData order, int orderIndex, string message)
    {
        var orderLabel = !string.IsNullOrWhiteSpace(order.AuftragNr)
            ? order.AuftragNr.Trim()
            : $"#{orderIndex + 1}";

        result.Warnings.Add($"Auftrag {orderLabel}: {message}");
    }

    private static string ReadString(XElement parent, string name, string fallback = "")
        => string.IsNullOrWhiteSpace(name) ? fallback.Trim() : (parent.Element(name)?.Value ?? fallback).Trim();

    private static string ReadSupplierName(XElement productElement, string fieldName)
    {
        var supplier = ReadString(productElement, fieldName);
        var separatorIndex = supplier.IndexOf('|');
        return (separatorIndex >= 0 ? supplier[..separatorIndex] : supplier).Trim();
    }

    private sealed record ExportAddressBlock(string Name, string ContactPerson);

    private sealed record PrepaymentStatus(bool IsOpen, bool IsPaid);

    private static bool ReadBool(XElement parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var raw = (parent.Element(name)?.Value ?? string.Empty).Trim();
        if (bool.TryParse(raw, out var boolValue))
        {
            return boolValue;
        }

        return raw switch
        {
            "1" => true,
            "0" => false,
            _ => false
        };
    }

    private static int ReadInt(XElement parent, string name)
        => int.TryParse(parent.Element(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static decimal ReadDecimal(XElement parent, string name)
        => TryReadDecimal(parent, name, out var value) ? value : 0m;

    private static bool TryReadDecimal(XElement parent, string name, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var raw = (parent.Element(name)?.Value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var directValue))
        {
            value = directValue;
            return true;
        }

        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.GetCultureInfo("de-CH"), out var localValue))
        {
            value = localValue;
            return true;
        }

        var sanitized = new string(raw
            .Where(ch => char.IsDigit(ch) || ch is '.' or ',' or '-' or '+')
            .ToArray());

        if (!string.IsNullOrWhiteSpace(sanitized) &&
            decimal.TryParse(sanitized.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sanitizedValue))
        {
            value = sanitizedValue;
            return true;
        }

        return false;
    }

    private static string ReadDeliveryPeriod(XElement parent, string name)
    {
        // Preserve free text and explicit mappings; ERP exports also use zus_liefertermin2.
        var element = parent.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
        if (element is null && string.Equals(name, XmlImportMappingSettings.DefaultOrderDeliveryPeriod,
                StringComparison.OrdinalIgnoreCase))
        {
            element = parent.Elements().FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "zus_liefertermin2", StringComparison.OrdinalIgnoreCase));
        }

        return (element?.Value ?? string.Empty).Trim();
    }

    private static DateTime? ReadNullableDate(XElement parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var raw = (parent.Element(name)?.Value ?? string.Empty).Trim();
        var dayMonthYearFormats = new[]
        {
            "d.M.yyyy", "dd.MM.yyyy", "d.M.yyyy H:mm:ss", "dd.MM.yyyy HH:mm:ss",
            "d/M/yyyy", "dd/MM/yyyy", "d/M/yyyy H:mm:ss", "dd/MM/yyyy HH:mm:ss"
        };
        var yearMonthDayFormats = new[]
        {
            "yyyy-M-d", "yyyy-MM-dd", "yyyy-M-d H:mm:ss", "yyyy-MM-dd HH:mm:ss",
            "yyyy-M-d'T'H:mm:ss", "yyyy-MM-dd'T'HH:mm:ss"
        };

        if (DateTime.TryParseExact(raw, dayMonthYearFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value) ||
            DateTime.TryParseExact(raw, yearMonthDayFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out value) ||
            DateTime.TryParse(raw, CultureInfo.GetCultureInfo("de-CH"), DateTimeStyles.AssumeLocal, out value) ||
            DateTime.TryParse(raw, CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.AssumeLocal, out value) ||
            DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out value))
        {
            return value.Date <= DateTime.MinValue.Date ? null : value;
        }

        return null;
    }
}
