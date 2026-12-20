#nullable disable
using System;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT.Communications;
using FleaHelper.Utils;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace FleaHelper
{
    [BepInPlugin("zzzNIKOzzz.FleaHelper", "FleaHelper", PluginVersion)]
    internal class FleaHelperPlugin : BasePlugin
    {
        public const string PluginVersion = "3.1.0";
        internal static new ManualLogSource Log;

        public static ConfigEntry<KeyCode> Hotkey { get; set; }
        public static ConfigEntry<double> BasePriceMultiplier { get; set; }
        public static ConfigEntry<EPostingCurrency> PostingCurrency { get; set; }
        public static ConfigEntry<KeyCode> ChangeCurrencyKey { get; set; }

        private static readonly EPostingCurrency[] _currencyValues =
            (EPostingCurrency[])Enum.GetValues(typeof(EPostingCurrency));

        private static readonly Dictionary<EPostingCurrency, string> CurrencyIds = new()
        {
            { EPostingCurrency.RUB, "5449016a4bdc2d6f028b456f" },
            { EPostingCurrency.USD, "5696686a4bdc2d6f028b456a" },
            { EPostingCurrency.EUR, "569668774bdc2d6f028b4568" }
        };

        private static string _pendingItemName = "";
        private static int _pendingPrice = 0;
        private static EPostingCurrency _pendingCurrency = EPostingCurrency.RUB;
        private static Dictionary<string, string> _localeCache = null;
        private static Action _keepAliveAction;
        private static Il2CppSystem.Action _keepAliveIl2CppAction;
        public static ConfigEntry<bool> UseServerPrices  { get; set; }

        public override void Load()
        {
            Log = base.Log;
            Log.LogInfo("_____FleaHelperPlugin от zzzNIKOzzz загружается____");

            Hotkey = Config.Bind("FleaHelper", "Быстрая клавиша", KeyCode.LeftControl,
                "Клавиша быстрой продажи выбранного предмета");
            BasePriceMultiplier = Config.Bind("FleaHelper", "Множитель базовой цены", 2.0,
                "Применяется, когда барахолка не открыта и кэш Offers пуст. " +
                "2.0 = ~2× базовой (близко к реальному max). 1.0 = базовая");
            PostingCurrency = Config.Bind("FleaHelper", "Валюта продажи", EPostingCurrency.RUB,
                "Валюта выставления лота");
            ChangeCurrencyKey = Config.Bind("FleaHelper", "Быстрое изменение валюты", KeyCode.None,
                "Клавиша переключения валюты продажи");
            UseServerPrices  = Config.Bind("FleaHelper", "Использовать серверный мод", true,
                "Запрашивать макс. цену у FleaHelperServer (user/mods). " +
                "Если мода нет / сервер недоступен — используется кэш Offers, затем Base × Multiplier");

            var harmony = new Harmony("zzzNIKOzzz.fleahelper");
            harmony.PatchAll();
            AddComponent<FleaHelperBehaviour>();
            Log.LogInfo("zzzNIKOzzz: Я сейчас ВСЕ предметы буду продавать!!!");
        }

        internal static void ChangeCurrency()
        {
            var currentIndex = Array.IndexOf(_currencyValues, PostingCurrency.Value);
            PostingCurrency.Value = _currencyValues[(currentIndex + 1) % _currencyValues.Length];
            ShowNotification("Currency set to " + PostingCurrency.Value);
        }

        private static bool IsItemSellableOnFlea(object item, Type itemType)
        {
            try
            {
                object template = GetPropertyValue(item, itemType, "Template");
                if (template == null) return true;
                var templateType = template.GetType();

                foreach (var name in new[] { "QuestItem", "IsQuestItem" })
                {
                    object val = GetPropertyValue(template, templateType, name)
                                 ?? GetFieldValue(template, templateType, name);
                    if (val is bool b && b)
                    {
                        Log.LogInfo($"[FleaHelper] Нельзя продать: {name}=true");
                        return false;
                    }
                }

                foreach (var name in new[] { "CanSellOnRagfair", "CanSellOnFlea", "SellableOnFlea", "SellableOnRagfair" })
                {
                    object val = GetPropertyValue(template, templateType, name)
                                 ?? GetFieldValue(template, templateType, name);
                    if (val is bool b && !b)
                    {
                        Log.LogInfo($"[FleaHelper] Нельзя продать: {name}=false");
                        return false;
                    }
                }

                foreach (var name in new[] { "NotSellable", "IsNotSellable" })
                {
                    object val = GetPropertyValue(template, templateType, name)
                                 ?? GetFieldValue(template, templateType, name);
                    if (val is bool b && b)
                    {
                        Log.LogInfo($"[FleaHelper] Нельзя продать: {name}=true");
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                Log.LogWarning("[FleaHelper] Ошибка проверки sellable: " + ex.Message);
                return true;
            }
        }

        internal static System.Collections.IEnumerator PostItemToFleaRoutine()
        {
            // === Получаем ItemUiContext ===
            Type itemUiContextType = FindType("EFT.UI.ItemUiContext");
            if (itemUiContextType == null) { ShowNotification("ItemUiContext not found"); yield break; }

            object itemUiContext = null;
            var staticInstanceProp = itemUiContextType.GetProperty("Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
            if (staticInstanceProp != null) itemUiContext = staticInstanceProp.GetValue(null);
            if (itemUiContext == null) itemUiContext = GetSingletonInstance(itemUiContextType);
            if (itemUiContext == null)
            {
                try
                {
                    var findMethod = typeof(UnityEngine.Object).GetMethod("FindObjectOfType",
                        BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                    if (findMethod != null)
                        itemUiContext = findMethod.Invoke(null, new object[] { itemUiContextType });
                }
                catch { }
            }
            if (itemUiContext == null) { ShowNotification("Нет контекста предмета (нет в инвентаре?)"); yield break; }

            // === Получаем Item ===
            object itemContext = GetPropertyValue(itemUiContext, itemUiContextType, "CurrentItemContext")
                                 ?? GetPropertyValue(itemUiContext, itemUiContextType, "_CurrentItemContext_k__BackingField");
            if (itemContext == null) { ShowNotification("Предмет не выбран"); yield break; }

            var itemContextType = itemContext.GetType();
            object item = GetPropertyValue(itemContext, itemContextType, "Item")
                          ?? GetFieldValue(itemContext, itemContextType, "Item");
            if (item == null) { ShowNotification("Нет предмета для продажи"); yield break; }

            var itemType = item.GetType();

            // === Метаданные предмета ===
            string templateId = null;
            object templateIdObj = null;
            try { templateId = GetPropertyValue(item, itemType, "StringTemplateId") as string; } catch { }
            try { templateIdObj = GetPropertyValue(item, itemType, "TemplateId"); } catch { }
            if (string.IsNullOrEmpty(templateId) && templateIdObj != null)
                try { templateId = ExtractMongoId(templateIdObj); } catch { }
            if (string.IsNullOrEmpty(templateId)) templateId = "unknown";

            string itemId = "unknown";
            try { itemId = ExtractItemId(item, itemType); } catch { }

            string shortName = templateId;
            try { shortName = GetShortName(item, itemType, templateId); } catch { }
            Log.LogInfo("Имя предмета: " + shortName);

            // === Проверка продаваемости ===
            if (!IsItemSellableOnFlea(item, itemType))
            {
                ShowNotification($"Нельзя продать: {shortName} (квестовый или запрещён)");
                yield break;
            }

            // === Ragfair ===
            object ragfairInstance = GetPropertyValue(itemUiContext, itemUiContextType, "_ragfair")
                                     ?? GetPropertyValue(itemUiContext, itemUiContextType, "Ragfair");
            if (ragfairInstance == null)
            {
                Type ragfairType0 = FindType("EFT.UI.Ragfair.RagFair");
                if (ragfairType0 != null) ragfairInstance = GetSingletonInstance(ragfairType0);
            }
            if (ragfairInstance == null) { ShowNotification("Барахолка недоступна"); yield break; }

            object handbook = GetPropertyValue(itemUiContext, itemUiContextType, "Handbook");

            // === Цена: сервер → кэш → base×multiplier ===
            int price = 0;

            // 1. Серверный мод (точный max, работает без UI)
            if (UseServerPrices .Value)
            {
                int serverPrice = GetMaxPriceFromServerFile(templateId);
                if (serverPrice > 0)
                {
                    // Кап: если серверный max абсурдно выше base — берём base × 3
                    int basePrice = GetBasePriceRaw(handbook, templateIdObj, templateId, item, itemType);
                    if (basePrice > 0 && serverPrice > basePrice * 5)
                    {
                        Log.LogWarning($"[FleaHelper] Server max {serverPrice} > base×5 ({basePrice * 5}) — капну");
                        serverPrice = basePrice * 3;
                    }
                    price = serverPrice;
                    Log.LogInfo($"[FleaHelper] → MAX с сервера (file) = {price}");
                }
            }

            // 2. Кэш Offers (если барахолка была открыта в этой сессии)
            if (price <= 0)
            {
                price = GetMaxPriceFromRagfairOffers(ragfairInstance, templateId);
                if (price > 0)
                    Log.LogInfo($"[FleaHelper] → MAX с барахолки (кэш) = {price}");
            }

            // 3. Фолбэк — Base × Multiplier
            if (price <= 0)
            {
                price = GetBasePriceFallback(handbook, templateIdObj, templateId, item, itemType);
                Log.LogInfo($"[FleaHelper] → BASE × {BasePriceMultiplier.Value} = {price}");
            }

            // === Выставление лота ===
            var ragType = ragfairInstance.GetType();
            string currencyId = CurrencyIds.GetValueOrDefault(PostingCurrency.Value, CurrencyIds[EPostingCurrency.RUB]);
            _pendingItemName = shortName;
            _pendingPrice = price;
            _pendingCurrency = PostingCurrency.Value;

            if (!CreateOffer(ragfairInstance, ragType, itemId, currencyId, price, shortName))
                ShowNotification($"Невозможно выставить лот {_pendingItemName} - смотри лог");
        }

        private static int GetBasePriceRaw(object handbook, object templateIdObj, string templateId, object item, Type itemType)
        {
            // тот же код, что в GetBasePriceFallback, но без умножения
            int basePrice = 0;
            if (handbook != null && templateIdObj != null)
            {
                try
                {
                    var m = handbook.GetType().GetMethod("GetBasePrice", BindingFlags.Public | BindingFlags.Instance);
                    if (m != null)
                    {
                        var res = m.Invoke(handbook, BuildPriceArgs(m.GetParameters(), templateIdObj, templateId));
                        if (res != null) basePrice = Convert.ToInt32(res);
                    }
                }
                catch { }
            }
            if (basePrice <= 0)
            {
                try
                {
                    object template = GetPropertyValue(item, itemType, "Template");
                    if (template != null)
                    {
                        var tt = template.GetType();
                        object credits = GetPropertyValue(template, tt, "CreditsPrice")
                                         ?? GetFieldValue(template, tt, "CreditsPrice");
                        if (credits != null) basePrice = Convert.ToInt32(credits);
                    }
                }
                catch { }
            }
            return basePrice;
        }

        private static Dictionary<string, int> _cachedPrices = null;
        private static DateTime _cachedPricesMtime = DateTime.MinValue;
        private static bool _pricesFileMissingLogged = false;

        private static int GetMaxPriceFromServerFile(string templateId)
        {
            try
            {
                string pricesPath = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "SPT_Runtime", "user", "mods", "FleaHelperServer", "prices.json");

                if (!File.Exists(pricesPath))
                {
                    if (!_pricesFileMissingLogged)
                    {
                        _pricesFileMissingLogged = true;
                        Log.LogWarning($"[FleaHelper] prices.json не найден: {pricesPath}. " +
                                       "Серверный мод не установлен или сервер ещё не записал файл (ждите ~5 сек после запуска)");
                    }
                    return 0;
                }
                _pricesFileMissingLogged = false;

                var mtime = File.GetLastWriteTimeUtc(pricesPath);
                if (_cachedPrices == null || mtime != _cachedPricesMtime)
                {
                    _cachedPricesMtime = mtime;
                    _cachedPrices = ParsePricesJson(File.ReadAllText(pricesPath));
                    Log.LogDebug($"[FleaHelper] prices.json перечитан, {(_cachedPrices?.Count ?? 0)} записей");
                }

                if (_cachedPrices != null && _cachedPrices.TryGetValue(templateId, out int price))
                    return price;

                return 0;
            }
            catch (Exception ex)
            {
                Log.LogWarning("[FleaHelper] GetMaxPriceFromServerFile error: " + ex.Message);
                return 0;
            }
        }

        private static Dictionary<string, int> ParsePricesJson(string json)
        {
            var dict = new Dictionary<string, int>();
            if (string.IsNullOrEmpty(json)) return dict;

            try
            {
                int pos = 0;
                while (pos < json.Length)
                {
                    int q1 = json.IndexOf('"', pos);
                    if (q1 < 0) break;
                    int q2 = json.IndexOf('"', q1 + 1);
                    if (q2 < 0) break;
                    string key = json.Substring(q1 + 1, q2 - q1 - 1);

                    int colon = json.IndexOf(':', q2);
                    if (colon < 0) break;

                    int start = colon + 1;
                    while (start < json.Length && char.IsWhiteSpace(json[start])) start++;
                    int end = start;
                    if (end < json.Length && json[end] == '-') end++;
                    while (end < json.Length && char.IsDigit(json[end])) end++;

                    if (end > start && int.TryParse(json.Substring(start, end - start), out int val))
                        dict[key] = val;

                    pos = end;
                }
            }
            catch { }

            return dict;
        }

        // ================= PRICE FROM OFFERS CACHE =================

        private static int GetMaxPriceFromRagfairOffers(object ragfairInstance, string templateId)
        {
            if (ragfairInstance == null || string.IsNullOrEmpty(templateId)) return 0;

            try
            {
                var ragfairType = ragfairInstance.GetType();
                object offersObj = GetPropertyValue(ragfairInstance, ragfairType, "Offers")
                                ?? GetFieldValue(ragfairInstance, ragfairType, "Offers")
                                ?? GetPropertyValue(ragfairInstance, ragfairType, "offers")
                                ?? GetFieldValue(ragfairInstance, ragfairType, "offers");
                if (offersObj == null) return 0;

                var offersType = offersObj.GetType();
                object iterable = offersObj;
                if (offersType.Name.Contains("WithNodes"))
                {
                    var inner = GetPropertyValue(offersObj, offersType, "Offers")
                             ?? GetFieldValue(offersObj, offersType, "Offers");
                    if (inner != null) iterable = inner;
                }

                var enumerable = iterable as System.Collections.IEnumerable;
                if (enumerable == null) return 0;

                int maxPrice = 0;
                int count = 0, matched = 0, rub = 0;

                foreach (var rawOffer in enumerable)
                {
                    count++;
                    if (rawOffer == null) continue;

                    try
                    {
                        object offer = rawOffer;
                        var rawType = rawOffer.GetType();
                        if (rawType.Name.Contains("Node") && !rawType.Name.Contains("Offer"))
                        {
                            var innerOffer = GetPropertyValue(rawOffer, rawType, "Offer")
                                          ?? GetFieldValue(rawOffer, rawType, "Offer");
                            if (innerOffer != null) offer = innerOffer;
                        }

                        var offerType = offer.GetType();

                        // templateId оффера
                        string offerTpl = null;
                        var itemProp = offerType.GetProperty("Item", BindingFlags.Public | BindingFlags.Instance);
                        if (itemProp != null)
                        {
                            var itemObj = itemProp.GetValue(offer);
                            if (itemObj != null)
                            {
                                var it = itemObj.GetType();
                                offerTpl = GetPropertyValue(itemObj, it, "StringTemplateId") as string;
                                if (string.IsNullOrEmpty(offerTpl))
                                {
                                    var tid = GetPropertyValue(itemObj, it, "TemplateId");
                                    if (tid != null) offerTpl = ExtractMongoId(tid);
                                }
                            }
                        }

                        if (string.IsNullOrEmpty(offerTpl) ||
                            !offerTpl.Equals(templateId, StringComparison.OrdinalIgnoreCase))
                            continue;
                        matched++;

                        // Протухшие / недоступные / бартерные пропускаем
                        try
                        {
                            var expiredP = offerType.GetProperty("Expired", BindingFlags.Public | BindingFlags.Instance);
                            if (expiredP != null && expiredP.GetValue(offer) is bool ex && ex) continue;

                            var notAvailP = offerType.GetProperty("NotAvailable", BindingFlags.Public | BindingFlags.Instance);
                            if (notAvailP != null && notAvailP.GetValue(offer) is bool na && na) continue;

                            var onlyMoneyP = offerType.GetProperty("OnlyMoney", BindingFlags.Public | BindingFlags.Instance);
                            if (onlyMoneyP != null && onlyMoneyP.GetValue(offer) is bool om && !om) continue;
                        }
                        catch { }

                        // Цена — RequirementsCost
                        int offerPrice = 0;
                        string currencyTpl = "5449016a4bdc2d6f028b456f";
                        try
                        {
                            var rcP = offerType.GetProperty("RequirementsCost", BindingFlags.Public | BindingFlags.Instance);
                            if (rcP != null && rcP.GetValue(offer) is int rc && rc > 0) offerPrice = rc;
                        }
                        catch { }

                        // Валюта — MoneyType
                        try
                        {
                            var mtP = offerType.GetProperty("MoneyType", BindingFlags.Public | BindingFlags.Instance);
                            if (mtP != null)
                            {
                                var mt = mtP.GetValue(offer);
                                if (mt != null)
                                {
                                    string mtName = mt.ToString().ToUpperInvariant();
                                    currencyTpl = mtName switch
                                    {
                                        "RUB" or "ROUBLES" => "5449016a4bdc2d6f028b456f",
                                        "USD" or "DOLLARS" => "5696686a4bdc2d6f028b456a",
                                        "EUR" or "EUROS" => "569668774bdc2d6f028b4568",
                                        _ => null
                                    };
                                }
                            }
                        }
                        catch { }

                        if (offerPrice <= 0) continue;

                        // Только RUB
                        const string RoubleTpl = "5449016a4bdc2d6f028b456f";
                        if (currencyTpl == RoubleTpl)
                        {
                            rub++;
                            if (offerPrice > maxPrice) maxPrice = offerPrice;
                        }
                    }
                    catch { }
                }

                if (count > 0)
                    Log.LogInfo($"[FleaHelper] Ragfair.Offers: всего={count}, совпадений={matched}, RUB={rub}, max={maxPrice}");
                return maxPrice;
            }
            catch (Exception ex)
            {
                Log.LogWarning("[FleaHelper] GetMaxPriceFromRagfairOffers: " + ex.Message);
                return 0;
            }
        }

        private static int GetBasePriceFallback(object handbook, object templateIdObj, string templateId, object item, Type itemType)
        {
            int basePrice = 0;
            if (handbook != null && templateIdObj != null)
            {
                try
                {
                    var hbType = handbook.GetType();
                    var m = hbType.GetMethod("GetBasePrice", BindingFlags.Public | BindingFlags.Instance);
                    if (m != null)
                    {
                        var res = m.Invoke(handbook, BuildPriceArgs(m.GetParameters(), templateIdObj, templateId));
                        if (res != null) basePrice = Convert.ToInt32(res);
                    }
                }
                catch { }
            }

            if (basePrice <= 0)
            {
                try
                {
                    object template = GetPropertyValue(item, itemType, "Template");
                    if (template != null)
                    {
                        var tt = template.GetType();
                        object credits = GetPropertyValue(template, tt, "CreditsPrice")
                                         ?? GetFieldValue(template, tt, "CreditsPrice");
                        if (credits != null) basePrice = Convert.ToInt32(credits);
                    }
                }
                catch { }
            }

            if (basePrice <= 0) basePrice = 10000;
            if (BasePriceMultiplier.Value > 1.0)
                basePrice = (int)(basePrice * BasePriceMultiplier.Value);
            return basePrice;
        }

        private static object[] BuildPriceArgs(ParameterInfo[] parms, object templateIdObj, string templateId)
        {
            object[] args = new object[parms.Length];
            for (int i = 0; i < parms.Length; i++)
            {
                var pt = parms[i].ParameterType;
                if (pt == typeof(string)) args[i] = templateId;
                else if (templateIdObj != null && pt.IsInstanceOfType(templateIdObj)) args[i] = templateIdObj;
                else if (pt == typeof(int) || pt == typeof(long)) args[i] = 0;
                else args[i] = null;
            }
            return args;
        }

        // ================= OFFER CREATION =================

        private static bool CreateOffer(object ragfair, Type ragType, string itemId, string currencyId, int price, string shortName)
        {
            try
            {
                var allMethods = ragType
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                    .Where(m => m.Name == "AddOffer" || m.Name == "AddPlayerOffer")
                    .ToList();

                if (allMethods.Count == 0)
                {
                    Log.LogError("[FleaHelper] AddOffer/AddPlayerOffer не найден на " + ragType.FullName);
                    ShowNotification("AddOffer не найден");
                    return false;
                }

                var addOfferMethod = allMethods.OrderByDescending(m => m.GetParameters().Length).First();
                var parameters = addOfferMethod.GetParameters();
                Log.LogDebug($"[FleaHelper] Используем: {addOfferMethod.Name}({string.Join(", ", parameters.Select(p => p.ParameterType.Name + " " + p.Name))})");

                object[] args = new object[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                {
                    var pt = parameters[i].ParameterType;
                    string pName = (parameters[i].Name ?? "").ToLowerInvariant();

                    if (pt == typeof(bool))
                        args[i] = false;
                    else if (pt == typeof(string))
                    {
                        if (pName.Contains("currency") || pName.Contains("money") || pName.Contains("payment"))
                            args[i] = currencyId;
                        else
                            args[i] = itemId;
                    }
                    else if (pt == typeof(int) || pt == typeof(long) || pt == typeof(short))
                    {
                        if (pName.Contains("price") || pName.Contains("cost") || pName.Contains("amount"))
                            args[i] = Convert.ChangeType(price, pt);
                        else if (pName.Contains("count") || pName.Contains("quantity"))
                            args[i] = Convert.ChangeType(1, pt);
                        else
                            args[i] = Convert.ChangeType(0, pt);
                    }
                    else if (pt == typeof(float) || pt == typeof(double))
                    {
                        if (pName.Contains("price") || pName.Contains("cost"))
                            args[i] = Convert.ChangeType(price, pt);
                        else
                            args[i] = Convert.ChangeType(0, pt);
                    }
                    else if (pt.Name == "Il2CppStringArray" || pt.Name == "String[]")
                        args[i] = CreateIl2CppStringArray(itemId, pt);
                    else if (pt.IsArray && pt.Name.Contains("Il2Cpp"))
                        args[i] = CreateRequirementsArray(pt, currencyId, price);
                    else if (pt.Name.Contains("Il2CppReferenceArray"))
                        args[i] = CreateRequirementsArray(pt, currencyId, price);
                    else if (pt.Name.Contains("Action"))
                    {
                        var cb = CreateCallback(pt);
                        if (cb == null)
                            Log.LogError($"[FleaHelper] Не удалось создать коллбэк для типа {pt.FullName}");
                        args[i] = cb;
                    }
                    else
                    {
                        try { args[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null; }
                        catch { args[i] = null; }
                    }
                }

                object invokeResult = addOfferMethod.Invoke(ragfair, args);

                if (addOfferMethod.ReturnType != typeof(void) && invokeResult == null)
                {
                    Log.LogWarning("[FleaHelper] AddOffer вернул null — лот, скорее всего, не создан");
                    ShowNotification("Предмет невозможно продать");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Log.LogError("Ошибка создания предложения: " + ex.Message + "\n" + ex.StackTrace);
                ShowNotification("Предмет невозможно продать (ошибка клиента)");
                return false;
            }
        }

        private static object CreateIl2CppStringArray(string itemId, Type arrayType)
        {
            var ctor = arrayType.GetConstructor(new[] { typeof(string[]) });
            if (ctor != null) return ctor.Invoke(new object[] { new[] { itemId } });

            ctor = arrayType.GetConstructor(new[] { typeof(int) });
            if (ctor != null)
            {
                var arr = ctor.Invoke(new object[] { 1 });
                var indexer = arrayType.GetProperty("Item");
                if (indexer != null) indexer.SetValue(arr, itemId, new object[] { 0 });
                return arr;
            }

            try
            {
                var elementType = arrayType.GetElementType();
                if (elementType != null)
                {
                    var il2cppType = Il2CppType.From(elementType);
                    var arr = Il2CppSystem.Array.CreateInstance(il2cppType, 1);
                    arr.SetValue((Il2CppSystem.Object)(Il2CppSystem.String)itemId, 0);
                    return arr;
                }
            }
            catch { }

            return null;
        }

        private static object CreateRequirementsArray(Type arrayType, string currencyId, int price)
        {
            try
            {
                Type elementType = arrayType.GetElementType();
                if (elementType == null && arrayType.IsGenericType)
                    elementType = arrayType.GetGenericArguments().FirstOrDefault();
                if (elementType == null) return null;

                object requirement = null;
                try { requirement = Activator.CreateInstance(elementType); }
                catch { return null; }
                if (requirement == null) return null;

                SetFieldOrProp(requirement, elementType, "_tpl", currencyId);
                SetFieldOrProp(requirement, elementType, "count", (double)price);

                try
                {
                    var ctor = arrayType.GetConstructor(new[] { typeof(int) });
                    if (ctor != null)
                    {
                        var arr = ctor.Invoke(new object[] { 1 });
                        var indexer = arrayType.GetProperty("Item");
                        if (indexer != null)
                        {
                            indexer.SetValue(arr, (Il2CppSystem.Object)requirement, new object[] { 0 });
                            return arr;
                        }
                    }
                }
                catch { }

                try
                {
                    var arrCtor = arrayType.GetConstructor(new[] { elementType.MakeArrayType() });
                    if (arrCtor != null)
                        return arrCtor.Invoke(new object[] { new[] { requirement } });
                }
                catch { }

                try
                {
                    var il2cppElementType = Il2CppType.From(elementType);
                    var arr = Il2CppSystem.Array.CreateInstance(il2cppElementType, 1);
                    arr.SetValue((Il2CppSystem.Object)requirement, 0);
                    return arr;
                }
                catch { }

                return null;
            }
            catch (Exception ex)
            {
                Log.LogError("Ошибка создания массива требований: " + ex.Message + "\n" + ex.StackTrace);
                return null;
            }
        }

        private static object CreateCallback(Type callbackType)
        {
            try
            {
                if (callbackType == typeof(Action) || callbackType == typeof(Il2CppSystem.Action))
                {
                    Action onCompleteAction = () =>
                    {
                        ShowNotification($"Лот создан: {_pendingItemName} за {_pendingPrice}{CurrencyHelper.GetSymbol(_pendingCurrency)}");
                    };

                    if (callbackType == typeof(Il2CppSystem.Action))
                    {
                        _keepAliveIl2CppAction = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(onCompleteAction);
                        return _keepAliveIl2CppAction;
                    }
                    _keepAliveAction = onCompleteAction;
                    return _keepAliveAction;
                }

                if (callbackType.IsGenericType)
                {
                    var genericDef = callbackType.GetGenericTypeDefinition();
                    if (genericDef == typeof(Action<>) || genericDef == typeof(Il2CppSystem.Action<>))
                    {
                        var argType = callbackType.GetGenericArguments()[0];
                        var method = typeof(FleaHelperPlugin).GetMethod(nameof(OnActionCallback),
                            BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(argType);
                        var managedDelegateType = typeof(Action<>).MakeGenericType(argType);
                        var managedDelegate = Delegate.CreateDelegate(managedDelegateType, method);
                        var convertMethod = typeof(DelegateSupport).GetMethod("ConvertDelegate", BindingFlags.Public | BindingFlags.Static);
                        if (convertMethod != null)
                            return convertMethod.MakeGenericMethod(callbackType).Invoke(null, new object[] { managedDelegate });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogError("[FleaHelper] CreateCallback error: " + ex.Message);
            }
            return null;
        }

        private static void OnActionCallback<T>(T result)
        {
            try
            {
                if (result == null)
                {
                    ShowNotification($"Лот создан: {_pendingItemName} за {_pendingPrice}{CurrencyHelper.GetSymbol(_pendingCurrency)}");
                    return;
                }

                var type = typeof(T);
                var succeededProp = type.GetProperty("Succeeded") ?? type.GetProperty("Success");
                bool isSuccess = true;
                if (succeededProp != null) isSuccess = (bool)succeededProp.GetValue(result);

                if (!isSuccess)
                {
                    var errorProp = type.GetProperty("Error");
                    string error = errorProp?.GetValue(result)?.ToString() ?? "Unknown error";
                    Log.LogError("[FleaHelper] Ошибка выставления лота: " + error);
                    if (!error.Contains("level -1") && !error.Contains("Unable to trade"))
                        ShowNotification("Предмет невозможно продать: " + error);
                    return;
                }

                Log.LogInfo("[FleaHelper] Сервер подтвердил создание лота.");
                ShowNotification($"Лот создан: {_pendingItemName} за {_pendingPrice}{CurrencyHelper.GetSymbol(_pendingCurrency)}");
            }
            catch (Exception ex)
            {
                Log.LogWarning("[FleaHelper] OnActionCallback error: " + ex.Message);
            }
        }

        // ================= UTILS =================

        private static string ExtractMongoId(object mongoIdObj)
        {
            if (mongoIdObj == null) return null;

            try
            {
                var type = mongoIdObj.GetType();
                string tn = type.FullName ?? type.Name;
                if (tn.Contains("Item") || tn.Contains("Weapon") || tn.Contains("Mod") ||
                    tn.Contains("Inventory") || tn.Contains("Template"))
                {
                    try
                    {
                        string direct = mongoIdObj.ToString();
                        if (!string.IsNullOrEmpty(direct) && direct.Length == 24 && IsHexString(direct))
                            return direct;
                    }
                    catch { }
                    return null;
                }

                string idStr = mongoIdObj.ToString();
                if (!string.IsNullOrEmpty(idStr) && idStr.Length == 24 && IsHexString(idStr))
                    return idStr;
            }
            catch (Exception ex) { Log.LogWarning("[ExtractMongoId] ToString fail: " + ex.Message); }

            var t = mongoIdObj.GetType();
            try
            {
                foreach (var prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    try
                    {
                        var val = prop.GetValue(mongoIdObj);
                        if (val is string s && s.Length == 24 && IsHexString(s)) return s;
                    }
                    catch { }
                }
                foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    try
                    {
                        var val = field.GetValue(mongoIdObj);
                        if (val is string s && s.Length == 24 && IsHexString(s)) return s;
                    }
                    catch { }
                }
            }
            catch { }

            return null;
        }

        private static bool IsHexString(string str)
        {
            if (string.IsNullOrEmpty(str)) return false;
            foreach (char c in str)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            return true;
        }

        private static string ExtractItemId(object item, Type itemType)
        {
            try
            {
                var idVal = GetPropertyValue(item, itemType, "Id") ?? GetFieldValue(item, itemType, "Id");
                if (idVal != null)
                {
                    string idStr = idVal.ToString();
                    if (!string.IsNullOrEmpty(idStr) && idStr != itemType.Name && idStr != "null")
                        return idStr;
                }
            }
            catch (Exception ex) { Log.LogWarning("[ExtractItemId] Id fail: " + ex.Message); }
            return "unknown";
        }

        private static string GetShortName(object item, Type itemType, string fallback)
        {
            string templateId = fallback;
            if (!string.IsNullOrEmpty(templateId) && templateId != "unknown")
            {
                string localeName = ResolveItemNameFromLocaleFile(templateId);
                if (!string.IsNullOrEmpty(localeName)) return localeName;
            }

            object template = GetPropertyValue(item, itemType, "Template");
            if (template != null)
            {
                var templateType = template.GetType();
                object templateShortName = GetPropertyValue(template, templateType, "ShortName");
                if (templateShortName != null)
                {
                    string result = TryGetLocalizedString(templateShortName, templateId);
                    if (!string.IsNullOrEmpty(result) && result != templateType.Name) return result;
                }
            }

            object shortNameObj = GetPropertyValue(item, itemType, "ShortName");
            if (shortNameObj == null) return fallback;

            string sn = TryGetLocalizedString(shortNameObj, templateId);
            if (!string.IsNullOrEmpty(sn) && sn != itemType.Name) return sn;

            return fallback;
        }

        private static string ResolveItemNameFromLocaleFile(string templateId)
        {
            if (string.IsNullOrEmpty(templateId)) return null;

            if (_localeCache == null)
            {
                _localeCache = LoadLocaleFile();
                if (_localeCache == null)
                {
                    Log.LogWarning("[Locale] Файл локализации не найден");
                    return null;
                }
                Log.LogDebug($"[Locale] Загружено {_localeCache.Count} записей локализации");
            }

            string[] keys =
            {
                templateId + " ShortName",
                "templates " + templateId + " ShortName",
                templateId + " Name",
                "templates " + templateId + " Name",
            };

            foreach (var key in keys)
            {
                if (_localeCache.TryGetValue(key, out string value) && !string.IsNullOrEmpty(value))
                    return value;
            }

            string[] prefixes = { "templates ", "items ", "" };
            foreach (var prefix in prefixes)
            {
                string candidate = prefix + templateId + " ShortName";
                if (_localeCache.TryGetValue(candidate, out string val) && !string.IsNullOrEmpty(val))
                    return val;
            }

            Log.LogDebug($"[Locale] Не найдено имя для templateId: {templateId}");
            return null;
        }

        private static Dictionary<string, string> LoadLocaleFile()
        {
            try
            {
                string gameRoot = AppDomain.CurrentDomain.BaseDirectory;
                string[] baseDirs =
                {
                    Path.Combine(gameRoot, "SPT_Data", "database", "locales", "global"),
                    Path.Combine(gameRoot, "SPT_Data", "Server", "database", "locales", "global"),
                    Path.Combine(gameRoot, "SPT_Runtime", "SPT_Data", "database", "locales", "global"),
                    Path.Combine(gameRoot, "Aki_Data", "Server", "database", "locales", "global"),
                };

                string[] languages = { "ru", "en" };

                foreach (var lang in languages)
                {
                    foreach (var dir in baseDirs)
                    {
                        string filePath = Path.Combine(dir, lang + ".json");
                        if (File.Exists(filePath))
                        {
                            Log.LogDebug("[Locale] Найден файл: " + filePath);
                            return ParseLocaleJson(File.ReadAllText(filePath));
                        }
                    }
                }

                try
                {
                    string[] files = Directory.GetFiles(gameRoot, "ru.json", SearchOption.AllDirectories);
                    foreach (var file in files)
                    {
                        if (file.Contains("locales") && file.Contains("global"))
                        {
                            Log.LogDebug("[Locale] Найден файл (поиск): " + file);
                            return ParseLocaleJson(File.ReadAllText(file));
                        }
                    }
                }
                catch { }
            }
            catch (Exception ex) { Log.LogWarning("[Locale] Ошибка загрузки: " + ex.Message); }
            return null;
        }

        private static Dictionary<string, string> ParseLocaleJson(string json)
        {
            var dict = new Dictionary<string, string>();
            try
            {
                int pos = 0;
                ParseJsonObject(json, ref pos, dict, "");
            }
            catch (Exception ex) { Log.LogWarning("[Locale] Ошибка парсинга JSON: " + ex.Message); }
            return dict.Count > 0 ? dict : null;
        }

        private static void ParseJsonObject(string json, ref int pos, Dictionary<string, string> dict, string prefix)
        {
            SkipJsonWhitespace(json, ref pos);
            if (pos >= json.Length || json[pos] != '{') return;
            pos++;

            while (true)
            {
                SkipJsonWhitespace(json, ref pos);
                if (pos >= json.Length) return;
                if (json[pos] == '}') { pos++; return; }

                string key = ParseJsonString(json, ref pos);
                if (key == null) return;

                SkipJsonWhitespace(json, ref pos);
                if (pos >= json.Length || json[pos] != ':') return;
                pos++;
                SkipJsonWhitespace(json, ref pos);

                string fullKey = string.IsNullOrEmpty(prefix) ? key : prefix + " " + key;

                if (pos < json.Length && json[pos] == '"')
                {
                    string value = ParseJsonString(json, ref pos);
                    if (value != null) dict[fullKey] = value;
                }
                else if (pos < json.Length && json[pos] == '{')
                {
                    ParseJsonObject(json, ref pos, dict, fullKey);
                }
                else
                {
                    SkipJsonValue(json, ref pos);
                }

                SkipJsonWhitespace(json, ref pos);
                if (pos < json.Length && json[pos] == ',') pos++;
            }
        }

        private static string ParseJsonString(string json, ref int pos)
        {
            if (pos >= json.Length || json[pos] != '"') return null;
            pos++;
            var sb = new System.Text.StringBuilder();

            while (pos < json.Length)
            {
                char c = json[pos];
                if (c == '"') { pos++; return sb.ToString(); }

                if (c == '\\' && pos + 1 < json.Length)
                {
                    char next = json[pos + 1];
                    if (next == '"') sb.Append('"');
                    else if (next == '\\') sb.Append('\\');
                    else if (next == 'n') sb.Append('\n');
                    else if (next == 't') sb.Append('\t');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == '/') sb.Append('/');
                    else if (next == 'u' && pos + 5 < json.Length)
                    {
                        string hex = json.Substring(pos + 2, 4);
                        try
                        {
                            int code = Convert.ToInt32(hex, 16);
                            sb.Append((char)code);
                            pos += 4;
                        }
                        catch { sb.Append(next); }
                    }
                    else sb.Append(next);
                    pos += 2;
                }
                else { sb.Append(c); pos++; }
            }
            return sb.ToString();
        }

        private static void SkipJsonWhitespace(string json, ref int pos)
        {
            while (pos < json.Length)
            {
                char c = json[pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                else break;
            }
        }

        private static void SkipJsonValue(string json, ref int pos)
        {
            if (pos >= json.Length) return;
            char c = json[pos];
            if (c == '[')
            {
                int depth = 0;
                while (pos < json.Length)
                {
                    if (json[pos] == '[') depth++;
                    else if (json[pos] == ']') { depth--; if (depth == 0) { pos++; return; } }
                    pos++;
                }
            }
            else if (c == '{')
            {
                int depth = 0;
                while (pos < json.Length)
                {
                    if (json[pos] == '{') depth++;
                    else if (json[pos] == '}') { depth--; if (depth == 0) { pos++; return; } }
                    pos++;
                }
            }
            else
            {
                while (pos < json.Length)
                {
                    char ch = json[pos];
                    if (ch == ',' || ch == '}' || ch == ']') return;
                    pos++;
                }
            }
        }

        private static string TryGetLocalizedString(object obj, string templateId = null)
        {
            if (obj == null) return null;

            if (obj is string strKey)
            {
                if (!string.IsNullOrEmpty(templateId))
                {
                    string resolved = ResolveItemNameFromLocaleFile(templateId);
                    if (!string.IsNullOrEmpty(resolved)) return resolved;
                }
                return strKey;
            }

            var type = obj.GetType();

            string rawKey = null;
            try
            {
                var field = type.GetField("_stringID", BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (field != null)
                {
                    var val = field.GetValue(obj);
                    if (val != null) rawKey = val.ToString();
                }
            }
            catch { }

            try
            {
                var localizedMethods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                    .Where(m => m.Name == "Localized").ToList();

                foreach (var method in localizedMethods)
                {
                    try
                    {
                        var parms = method.GetParameters();
                        object result = parms.Length == 0
                            ? method.Invoke(obj, null)
                            : method.Invoke(obj, new object[parms.Length]);
                        if (result != null)
                        {
                            string str = result.ToString();
                            if (!string.IsNullOrEmpty(str)
                                && !str.Contains("LocalizedString")
                                && !str.Contains("MongoID"))
                                return str;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                var valProp = type.GetProperty("Value",
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (valProp != null)
                {
                    var val = valProp.GetValue(obj);
                    if (val != null)
                    {
                        string str = val.ToString();
                        if (!string.IsNullOrEmpty(str)
                            && !str.Contains("LocalizedString")
                            && !str.Contains("MongoID"))
                            return str;
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(templateId))
            {
                string resolved = ResolveItemNameFromLocaleFile(templateId);
                if (!string.IsNullOrEmpty(resolved)) return resolved;
            }

            if (!string.IsNullOrEmpty(rawKey)) return rawKey;

            string s = obj.ToString();
            if (s.Contains("ShortName") || s.Contains("LocalizedString") || (s.Length == 24 && IsHexString(s)))
                return null;
            return s;
        }

        private static void SetFieldOrProp(object obj, Type type, string name, object value)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field != null)
            {
                field.SetValue(obj, ConvertValue(value, field.FieldType));
                return;
            }

            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            if (prop != null && prop.CanWrite)
                prop.SetValue(obj, ConvertValue(value, prop.PropertyType));
        }

        private static object ConvertValue(object value, Type targetType)
        {
            if (value == null) return null;
            Type sourceType = value.GetType();
            if (targetType == sourceType) return value;

            if (targetType == typeof(int)) return Convert.ToInt32(value);
            if (targetType == typeof(long)) return Convert.ToInt64(value);
            if (targetType == typeof(double)) return Convert.ToDouble(value);
            if (targetType == typeof(float)) return Convert.ToSingle(value);
            if (targetType == typeof(string)) return value.ToString();
            if (targetType.Name.Contains("String") && sourceType == typeof(string)) return value.ToString();
            return value;
        }

        private static object GetPropertyValue(object obj, Type type, string propName)
        {
            try
            {
                var prop = type.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (prop != null) return prop.GetValue(obj);
            }
            catch { }
            return null;
        }

        private static object GetFieldValue(object obj, Type type, string fieldName)
        {
            try
            {
                var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (field != null) return field.GetValue(obj);
            }
            catch { }
            return null;
        }

        private static object GetSingletonInstance(Type type)
        {
            try
            {
                var singletonType = typeof(Singleton<>).MakeGenericType(type);
                var instantiatedProp = singletonType.GetProperty("Instantiated", BindingFlags.Public | BindingFlags.Static);
                if (instantiatedProp != null && (bool)instantiatedProp.GetValue(null))
                {
                    var instanceProp = singletonType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    if (instanceProp != null) return instanceProp.GetValue(null);
                }
            }
            catch { }
            return null;
        }

        internal static void ShowNotification(string message)
        {
            try { Log.LogInfo("[Уведомление] " + message); } catch { }

            try
            {
                var nmType = typeof(NotificationManager);
                bool invoked = false;

                foreach (var m in nmType
                             .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)
                             .Where(m => m.Name == "DisplayMessageNotification")
                             .OrderBy(m => m.GetParameters().Length))
                {
                    if (TryInvokeNotification(m, null, message)) { invoked = true; break; }
                }

                if (!invoked && Singleton<NotificationManager>.Instantiated)
                {
                    var nm = Singleton<NotificationManager>.Instance;
                    if (nm != null)
                    {
                        foreach (var m in nmType
                                     .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                                     .Where(m => m.Name == "DisplayMessageNotification")
                                     .OrderBy(m => m.GetParameters().Length))
                        {
                            if (TryInvokeNotification(m, nm, message)) { invoked = true; break; }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.LogWarning("[FleaHelper] ShowNotification fail: " + ex.Message); }
        }

        private static bool TryInvokeNotification(MethodInfo m, object target, string message)
        {
            try
            {
                var p = m.GetParameters();
                object[] args = new object[p.Length];
                for (int i = 0; i < p.Length; i++)
                {
                    var pt = p[i].ParameterType;
                    if (pt == typeof(string)) args[i] = message;
                    else if (pt == typeof(bool)) args[i] = false;
                    else if (pt.IsEnum)
                    {
                        var vals = Enum.GetValues(pt);
                        args[i] = vals.Length > 0 ? vals.GetValue(0) : Activator.CreateInstance(pt);
                    }
                    else if (!pt.IsValueType) args[i] = null;
                    else return false;
                }
                m.Invoke(target, args);
                return true;
            }
            catch (Exception ex)
            {
                Log.LogWarning($"[FleaHelper] TryInvoke {m.Name}/{m.GetParameters().Length}: {ex.Message}");
                return false;
            }
        }

        private static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var type = asm.GetType(fullName);
                    if (type != null) return type;
                }
                catch { }
            }
            return null;
        }
    }

    internal class FleaHelperBehaviour : MonoBehaviour
    {
        private bool _hotkeyWasPressed = false;
        private bool _selling = false;

        private void Update()
        {
            if (FleaHelperPlugin.ChangeCurrencyKey.Value != KeyCode.None &&
                Input.GetKey(FleaHelperPlugin.ChangeCurrencyKey.Value))
            {
                if (!_hotkeyWasPressed)
                {
                    _hotkeyWasPressed = true;
                    FleaHelperPlugin.ChangeCurrency();
                }
            }

            if (Input.GetKey(FleaHelperPlugin.Hotkey.Value) && !_selling)
            {
                if (!_hotkeyWasPressed)
                {
                    _hotkeyWasPressed = true;
                    _selling = true;
                    StartCoroutine(SellWrapper());
                }
            }

            if (!Input.GetKey(FleaHelperPlugin.Hotkey.Value) &&
                (FleaHelperPlugin.ChangeCurrencyKey.Value == KeyCode.None ||
                 !Input.GetKey(FleaHelperPlugin.ChangeCurrencyKey.Value)))
            {
                _hotkeyWasPressed = false;
            }
        }

        private System.Collections.IEnumerator SellWrapper()
        {
            yield return FleaHelperPlugin.PostItemToFleaRoutine();
            _selling = false;
        }
    }

    public enum EPostingCurrency
    {
        RUB,
        USD,
        EUR
    }
}