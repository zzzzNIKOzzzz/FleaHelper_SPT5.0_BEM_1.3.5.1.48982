using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using HarmonyLib;

namespace FleaHelper.Patches
{
    [HarmonyPatch]
    internal class BackendError_Patch
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            // 1. PreloaderUI.ShowErrorScreen
            var preloaderType = AccessTools.TypeByName("EFT.UI.PreloaderUI");
            if (preloaderType != null)
            {
                foreach (var method in preloaderType.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static))
                {
                    if (method.Name != "ShowErrorScreen") continue;

                    // Пропускаем generic-методы, чтобы не провоцировать предупреждения Il2CppInterop
                    if (method.IsGenericMethod || (method.DeclaringType?.IsGenericType ?? false))
                    {
                        FleaHelperPlugin.Log.LogDebug(
                            $"[FleaHelper] Пропущен generic-метод: PreloaderUI.ShowErrorScreen");
                        continue;
                    }

                    FleaHelperPlugin.Log.LogInfo(
                        $"[FleaHelper] Найден метод для патча: PreloaderUI.ShowErrorScreen(" +
                        $"{string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})");
                    yield return method;
                }
            }

            // 2. MessageWindow.Show
            var messageWindowType = AccessTools.TypeByName("EFT.UI.MessageWindow");
            if (messageWindowType != null)
            {
                foreach (var method in messageWindowType.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static))
                {
                    if (method.Name != "Show") continue;

                    // Пропускаем generic-методы
                    if (method.IsGenericMethod || (method.DeclaringType?.IsGenericType ?? false))
                    {
                        FleaHelperPlugin.Log.LogDebug(
                            $"[FleaHelper] Пропущен generic-метод: MessageWindow.Show");
                        continue;
                    }

                    // Пропускаем методы с большим числом параметров (они часто inlined)
                    if (method.GetParameters().Length > 5)
                    {
                        FleaHelperPlugin.Log.LogDebug(
                            $"[FleaHelper] Пропущен потенциально inlined метод: MessageWindow.Show(" +
                            $"{string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})");
                        continue;
                    }

                    FleaHelperPlugin.Log.LogInfo(
                        $"[FleaHelper] Найден метод для патча: MessageWindow.Show(" +
                        $"{string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})");
                    yield return method;
                }
            }
        }

        [HarmonyPrefix]
        static bool Prefix(object[] __args)
        {
            try
            {
                foreach (var arg in __args)
                {
                    if (arg is string str)
                    {
                        if (str.Contains("Unable to trade") ||
                            str.Contains("flea market") ||
                            str.Contains("before level"))
                        {
                            FleaHelperPlugin.Log.LogInfo(
                                "[FleaHelper] Перехвачено окно ошибки бэкенда: " + str);

                            FleaHelperPlugin.ShowNotification(
                                "Предмет невозможно продать (ограничение сервера)");
                            return false;
                        }
                    }
                }
            }
            catch { }

            return true;
        }
    }
}