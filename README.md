![SPT](https://img.shields.io/badge/SPT-5.0.0-blue?style=flat-square)
![EFT](https://img.shields.io/badge/EFT-1.3.5.1.48982-lightgrey?style=flat-square)
![BepInEx](https://img.shields.io/badge/BepInEx-6.0.0--be.788-orange?style=flat-square)
![IL2CPP](https://img.shields.io/badge/Runtime-IL2CPP-purple?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-6.0-512BD4?style=flat-square)
![License](https://img.shields.io/badge/License-Custom%20%2F%20SPT--only-red?style=flat-square)
![Status](https://img.shields.io/badge/Status-Working-brightgreen?style=flat-square)


# FleaHelper SPT 5.0
## ✨✨Полноценная работа на версии SPT5.0_BEM_1.3.5.1.48982✨✨
***FleaHelper*** - плагин быстрой продажи предметов на барахолке

## Возможности
***Продажа одной кнопкой*** — выделите предмет в инвентаре, нажмите горячую клавишу — предмет автоматически выставится на барахолку по цене из справочника (Handbook).
Переключение валюты — рубли, доллары или евро. Переключается на лету отдельной клавишей, без перезахода в меню.

***Внутриигровые уведомления*** — после выставления лота показывает всплывающее уведомление с названием предмета, ценой и валютой.

***Локализация*** — названия предметов отображаются на языке вашей игры (русский, английский и др.) благодаря прямому чтению файлов локализации сервера SPT.

***Обход лимитов*** — опциональная настройка для игнорирования ограничений на количество активных лотов.

## Установка
Скопируйте [Release](https://github.com/zzzzNIKOzzzz/FleaHelper_SPT5.0_BEM_1.3.5.1.48982/releases) в папку с игрой

Запустите игру — плагин создаст конфигурацию при первом запуске

## Настройка
Все настройки доступны в файле BepInEx/config/com.zzzNIKOzzz.fleahelper.cfg или через Configuration Manager (F12 в игре):

## Использование
- Откройте инвентарь
- Наведите курсор на предмет
- Нажмите горячую клавишу (по умолчанию **LeftControl**) — предмет выставится на барахолку
- В правом нижнем углу появится уведомление: «Лот создан: (Имя предмета) по цене (Цена предмета)»

## Технические детали
Вся работа с игровыми типами — через IL2CPP-рефлексию (без прямых ссылок на сборки EFT).
Локализация читается напрямую из SPT_Data/database/locales/global/ru.json — работает для любого языка сервера.
Совместимость с Il2CppReferenceArray<T>, Il2CppStringArray, DelegateSupport.ConvertDelegate.
Поддержка MongoID — 24-символьные hex-идентификаторы EFT.
 
## Требования
SPT 5.0
BepInEx 6.0.0-be.788+ (IL2CPP)

## Благодарности

- **SPT team** — за сам проект.
- **BepInEx / HarmonyX / Il2CppInterop** — за инфраструктуру, на которой всё держится.
- Сообществу SPT-модеров — за то, что документация и примеры вообще существуют.

## Автор
zzzNIKOzzz

## Оригинальная идея:
[QuickSellFlea](https://sp-mod.com/mod/2407/quicksellflea) мод от [Lacyway](https://sp-mod.com/user/47969/lacyway)  (версия для SPT 4.1.6 / Mono)

## Лицензия:
MIT — делай что хочешь, просто не забудь упомянуть автора.

<img width="450" height="39" alt="2026-10-09_02-01-24" src="https://github.com/user-attachments/assets/157bc4e7-ceb4-4186-bacf-8bb93e347201" />
<img width="428" height="38" alt="2026-10-09_02-02-07" src="https://github.com/user-attachments/assets/5f0d7da2-5586-49ea-9428-9f1b17163c18" />
<img width="673" height="40" alt="2026-11-02_00-14-25" src="https://github.com/user-attachments/assets/91db6e08-6fb6-4745-9ec7-c6138786e65d" />
