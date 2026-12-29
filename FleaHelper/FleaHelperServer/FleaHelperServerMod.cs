using System.Collections;
using System.Reflection;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;

namespace FleaHelperServer;


[Injectable(TypePriority = OnLoadOrder.Preload)]


public class FleaHelperServerMod(ModHelper modHelper, IServiceProvider serviceProvider) : IOnLoad
{
    private static object? _offerService;
    private static MethodInfo? _getOffersMethod;
    private static System.Threading.Timer? _timer;
    private static string? _pricesFilePath;
    private static bool _firstDumpLogged = false;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        // --- Ищем RagfairOfferService ---
        var candidates = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => { try { return a.GetTypes(); } catch { return Array.Empty<Type>(); } })
            .Where(t => t.IsClass
                        && t.Name.Contains("Ragfair", StringComparison.OrdinalIgnoreCase)
                        && t.Name.Contains("Offer", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var type in candidates)
        {
            object? svc = null;
            try { svc = serviceProvider.GetService(type); }
            catch { continue; }
            if (svc == null) continue;

            var getOffers = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "GetOffers" && m.GetParameters().Length == 0);
            if (getOffers == null) continue;

            _offerService = svc;
            _getOffersMethod = getOffers;
            Console.WriteLine($"[FleaHelperServer] OfferService resolved: {type.FullName}");
            break;
        }

        if (_offerService == null)
        {
            Console.WriteLine("[FleaHelperServer] OfferService NOT resolved — prices.json не будет создан");
            return Task.CompletedTask;
        }

        // --- Путь для prices.json (рядом с DLL мода) ---
        var modPath = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        _pricesFilePath = Path.Combine(modPath, "prices.json");

        // --- Дамп: первый через 5 сек, потом каждые 30 сек ---
        _timer = new System.Threading.Timer(_ => DumpPrices(), null,
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));

        return Task.CompletedTask;
    }

    private static void DumpPrices()
    {
        if (_offerService == null || _getOffersMethod == null || _pricesFilePath == null)
            return;

        try
        {
            var offersObj = _getOffersMethod.Invoke(_offerService, null);
            if (offersObj is not IEnumerable offers) return;

            const string RUB = "5449016a4bdc2d6f028b456f";
            var prices = new Dictionary<string, int>();
            int totalOffers = 0, matched = 0;

            foreach (var offer in offers)
            {
                totalOffers++;
                if (offer == null) continue;

                try
                {
                    var offerType = offer.GetType();

                    // Items[0].Template
                    var itemsProp = offerType.GetProperty("Items") ?? offerType.GetProperty("items");
                    var items = itemsProp?.GetValue(offer) as IEnumerable;
                    object? rootItem = null;
                    if (items != null) foreach (var it in items) { rootItem = it; break; }
                    if (rootItem == null) continue;

                    var rootType = rootItem.GetType();
                    var tplProp = rootType.GetProperty("Template")
                               ?? rootType.GetProperty("_tpl")
                               ?? rootType.GetProperty("TemplateId");
                    var tpl = tplProp?.GetValue(rootItem)?.ToString();
                    if (string.IsNullOrEmpty(tpl)) continue;
                    matched++;

                    // Requirements → RUB
                    var reqsProp = offerType.GetProperty("Requirements") ?? offerType.GetProperty("requirements");
                    var reqs = reqsProp?.GetValue(offer) as IEnumerable;
                    if (reqs == null) continue;

                    int totalPrice = 0;
                    foreach (var req in reqs)
                    {
                        if (req == null) continue;
                        var reqType = req.GetType();
                        var reqTplProp = reqType.GetProperty("_tpl")
                                      ?? reqType.GetProperty("Template")
                                      ?? reqType.GetProperty("TemplateId");
                        var reqTpl = reqTplProp?.GetValue(req)?.ToString();
                        if (!string.Equals(reqTpl, RUB, StringComparison.OrdinalIgnoreCase)) continue;

                        var cntProp = reqType.GetProperty("count") ?? reqType.GetProperty("Count");
                        var cntObj = cntProp?.GetValue(req);
                        if (cntObj == null) continue;

                        totalPrice = Convert.ToInt32(cntObj);
                        break;
                    }
                    if (totalPrice <= 0) continue;

                    // Сколько единиц в оффере (стак)
                    int quantity = 1;
                    try
                    {
                        var qtyProp = offerType.GetProperty("TotalItemCount")
                                   ?? offerType.GetProperty("Quantity");
                        var qtyObj = qtyProp?.GetValue(offer);
                        if (qtyObj != null)
                        {
                            int q = Convert.ToInt32(qtyObj);
                            if (q > 0) quantity = q;
                        }
                    }
                    catch { }

                    // Цена ЗА ЕДИНИЦУ (а не за весь стак)
                    int pricePerUnit = quantity > 1 ? totalPrice / quantity : totalPrice;
                    if (pricePerUnit <= 0) continue;

                    if (!prices.ContainsKey(tpl) || pricePerUnit > prices[tpl])
                        prices[tpl] = pricePerUnit;
                }
                catch { /* skip broken offer */ }
            }

            var json = JsonSerializer.Serialize(prices);
            var tmp = _pricesFilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _pricesFilePath, true);

            // Логируем только первый успешный дамп — дальше тишина
            if (!_firstDumpLogged)
            {
                _firstDumpLogged = true;
                Console.WriteLine($"[FleaHelperServer] prices.json created: {prices.Count} items " +
                                  $"({totalOffers} offers, {matched} matched) -> {_pricesFilePath}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FleaHelperServer] DumpPrices error: {ex.Message}");
        }
    }
}