using System;
using System.Collections.Generic;
using System.Linq;
using MonitoringDisplay.Plugins;

namespace MonitoringDisplay.DiscordVoice;

/// <summary>The voice call of the Discord client: the channel, who is in it, who speaks and the ping.</summary>
public sealed class DiscordVoicePlugin : IPanelPlugin
{
    /// <summary>The author's application. Not approved by Discord, so it lets in only its owner and testers.</summary>
    const string Application = "1583145880809119817";

    IPluginContext? _context;
    Call? _call;
    VoiceWidget? _widget;
    CallCondition? _condition;

    bool Russian => _context?.Language == "ru";
    string T(string ru, string en) => Russian ? ru : en;

    public int ApiVersion => PluginApi.Version;
    public string Id => "discord-voice";
    public string Name => "Discord";
    public string Description => T("Виджет голосового звонка и условие для раскладки. При первом включении Discord спросит доступ.",
                                   "A widget of the voice call and a condition for layouts. Discord asks for access the first time.");

    public IReadOnlyList<IPanelWidget> Widgets => _widget == null ? [] : [_widget];

    public IReadOnlyList<IPanelCondition> Conditions => _condition == null ? [] : [_condition];

    public IReadOnlyList<PluginOption> Options =>
    [
        new("channel", T("Показывать название канала", "Show the channel name"), true),
        new("avatars", T("Показывать аватары", "Show avatars"), true),
        new("shrink", T("Скрывать аватары для экономии места", "Hide avatars to save space"), true,
            T("Аватары пропадают, если с ними список участников не помещается на карточке.",
              "Avatars go away when the list of people does not fit on the card with them."), "avatars"),
        new("status", T("Показывать статус участника", "Show the status of people"), true,
            T("Значки выключенного микрофона и звука. Жёлтый значок означает, что их выключил сервер.",
              "Icons of a muted microphone and sound. A yellow icon means the server muted them.")),
        new("ping", T("Показывать задержку", "Show the ping"), true),
        new("chart", T("Отображать график задержки", "Show the ping chart"), true,
            T("Столбики на фоне карточки, один на каждое измерение Discord. Полная высота — 150 мс, при большей задержке шкала растягивается.",
              "Bars in the background of the card, one for every measurement of Discord. Full height is 150 ms, a longer ping stretches the scale."))
    ];

    public void Start(IPluginContext context)
    {
        _context = context;
        _call = new Call(Application, context.DataFolder, context.Log);
        _widget = new VoiceWidget(context, _call);
        _condition = new CallCondition(context, _call);
        _call.Start();
    }

    public void Dispose() => _call?.Dispose();
}

/// <summary>Brings up a layout of the panel while the user is in a call.</summary>
sealed class CallCondition(IPluginContext context, Call call) : IPanelCondition
{
    public string Id => "in-call";
    public string Title => context.Language == "ru" ? "идёт звонок в Discord" : "a Discord call is on";
    public string Note => context.Language == "ru"
        ? "Вы в голосовом канале или в личном звонке, даже если в нём больше никого нет. После выхода раскладка держится 2 секунды."
        : "You are in a voice channel or a private call, even alone. The layout stays for 2 seconds after you leave.";
    public bool Holds => call.On;
}

sealed class VoiceWidget(IPluginContext context, Call call) : IPanelWidget
{
    string T(string ru, string en) => context.Language == "ru" ? ru : en;

    public string Id => "call";
    public string Title => T("Звонок Discord", "Discord call");
    public IReadOnlyList<PlaceSize> Sizes => [PlaceSize.Small, PlaceSize.Large, PlaceSize.ExtraLarge];
    public string Color => "#9085e9";

    public string Condition => T("идёт звонок", "a call is on");
    public bool Active => call.On;

    public IReadOnlyDictionary<string, object?> Values
    {
        get
        {
            var v = call.View();
            bool on = v.State == CallState.InCall;
            var time = DateTime.UtcNow - v.Since;
            return new Dictionary<string, object?>
            {
                ["title"] = on && context.Option("channel") && !string.IsNullOrWhiteSpace(v.Channel) ? v.Channel : "Discord",
                ["time"] = !on ? "" : time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time:m\\:ss}",
                ["ping"] = on && context.Option("ping") && v.Ping is { } ping ? Math.Round(ping) + T(" мс", " ms") : "",
                ["pings"] = on && context.Option("chart") ? v.Pings : [],
                ["note"] = v.State switch
                {
                    CallState.Off => T("Discord не запущен", "Discord is not running"),
                    CallState.Asking => T("Подтвердите доступ в Discord", "Confirm the access in Discord"),
                    CallState.Denied => T("Доступ к Discord не дан", "No access to Discord"),
                    CallState.Idle => T("Не в звонке", "Not in a call"),
                    _ => ""
                },
                ["avatars"] = context.Option("avatars"),
                ["shrink"] = context.Option("shrink"),
                ["status"] = context.Option("status"),
                ["people"] = v.People.Select(p => new { id = p.Id, name = p.Name, avatar = p.Avatar, mute = p.Mute, deaf = p.Deaf, speaking = p.Speaking }).ToList()
            };
        }
    }

    public string Html(PlaceSize size) => """
        <div class="pings"></div>
        <div class="hd"><span class="lbl"><span data-t="title"></span></span><span class="r"><span data-t="time"></span><b data-t="ping"></b></span></div>
        <div class="people"></div>
        <div class="note" data-t="note"></div>
        """;

    public string Css => """
        position:relative;
        .hd,.people,.note{position:relative}
        .hd .lbl{flex:0 1 auto;min-width:0;text-transform:none;letter-spacing:0}
        .hd .lbl:before{flex:none}
        .hd .lbl span{overflow:hidden;text-overflow:ellipsis}
        .hd .r{flex:none;display:flex;gap:18px;font-variant-numeric:tabular-nums}
        .hd .r b{font-weight:400;color:var(--t2)}
        .hd .r :empty{display:none}
        .pings{position:absolute;inset:30% 0 0 0;display:flex;align-items:flex-end;justify-content:flex-end;gap:6px;padding:0 14px;opacity:.16}
        .pings i{flex:0 1 auto;background:var(--c);border-radius:6px 6px 0 0;transition:height .4s ease}
        .people{flex:1;min-height:0;display:grid;align-content:start;margin-top:10px;column-gap:28px}
        .people:empty{display:none}
        .p{display:flex;align-items:center;gap:.4em;min-width:0;color:var(--t2);transition:color .15s}
        .p img{width:1.5em;height:1.5em;border-radius:50%;flex:none;background:rgba(255,255,255,.08);box-shadow:0 0 0 0 var(--c);transition:box-shadow .15s}
        .p .dot{width:.3em;height:.3em;border-radius:50%;flex:none;background:rgba(255,255,255,.14);transition:background .15s}
        .p .nm{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .p svg{width:.9em;height:.9em;flex:none;fill:none;stroke:var(--t3);stroke-width:2;stroke-linecap:round;stroke-linejoin:round}
        .p svg.srv{stroke:var(--warn)}
        .p.on{color:var(--t1)}
        .p.on img{box-shadow:0 0 0 .1em var(--card),0 0 0 .2em var(--c)}
        .p.on .dot{background:var(--c)}
        .p.more{color:var(--t3)}
        .note{flex:1;display:flex;align-items:center;justify-content:center;text-align:center;font-size:40px;color:var(--t3)}
        .note:empty{display:none}
        """;

    // Список подбирает высоту строки и число колонок под место: сначала крупные строки с
    // аватарами, затем ниже, и только потом без аватаров. Узлы пересоздаются, когда меняется
    // состав или размер, иначе аватары мигали бы каждую секунду.
    public string Script => """
        const list = card.querySelector('.people'), people = values.people || [];
        const W = list.clientWidth || card.clientWidth - 60, H = card.clientHeight - 40 - 56 - 10;
        const fit = (n, rows, perEm, part) => {
          for (const h of rows){
            const font = h * part, most = Math.max(1, Math.floor((W + 28) / (font * perEm + 28))), lines = Math.max(1, Math.floor(H / h));
            for (let c = 1; c <= most; c++) if (c * lines >= n) return {h, c, n, part};
          }
          const h = rows[rows.length - 1], c = Math.max(1, Math.floor((W + 28) / (h * part * perEm + 28)));
          return {h, c, n: c * Math.max(1, Math.floor(H / h)), part, over: true};
        };
        let pics = values.avatars, f = fit(people.length, pics ? [100, 86, 74, 64] : [84, 70, 60, 52], pics ? 8 : 7, pics ? .52 : .64);
        if (pics && values.shrink && f.over){ pics = false; f = fit(people.length, [60, 52], 7, .64); }
        const shown = f.over ? people.slice(0, f.n - 1) : people;
        const key = JSON.stringify([pics, f, people.length, shown.map(p => [p.id, p.name, p.avatar])]);
        if (list.dataset.key !== key){
          list.dataset.key = key;
          list.replaceChildren();
          list.style.gridTemplateColumns = `repeat(${f.c},minmax(0,1fr))`;
          list.style.gridAutoRows = f.h + 'px';
          list.style.fontSize = f.h * f.part + 'px';
          for (const p of shown){
            const el = document.createElement('div');
            el.className = 'p';
            const mark = document.createElement(pics ? 'img' : 'span');
            if (pics) mark.src = p.avatar; else mark.className = 'dot';
            const name = document.createElement('span');
            name.className = 'nm';
            name.textContent = p.name;
            const icons = document.createElement('span');
            icons.style.cssText = 'display:flex;gap:.2em;flex:none';
            el.append(mark, name, icons);
            list.append(el);
          }
          if (f.over){
            const el = document.createElement('div');
            el.className = 'p more';
            el.textContent = '+' + (people.length - shown.length);
            list.append(el);
          }
        }
        const svg = (level, path) => level ? `<svg viewBox="0 0 24 24"${level > 1 ? ' class="srv"' : ''}>${path}<path d="M3 3l18 18"/></svg>` : '';
        shown.forEach((p, i) => {
          const el = list.children[i];
          el.classList.toggle('on', p.speaking);
          const html = values.status ? svg(p.mute, '<path d="M9 9V6a3 3 0 0 1 6 0v6M9 12a3 3 0 0 0 4.5 2.6M5 11a7 7 0 0 0 11 5.7M19 11a7 7 0 0 1-.6 2.8M12 18v3"/>')
                                     + svg(p.deaf, '<path d="M4 16v-3a8 8 0 0 1 2-5.3M9.5 5.4A8 8 0 0 1 20 13v3M4 15h3v5H5a1 1 0 0 1-1-1zM20 15h-3v2"/>') : '';
          if (el.dataset.icons !== html){ el.dataset.icons = html; el.lastChild.innerHTML = html; }
        });

        const bars = card.querySelector('.pings'), most = size === 'F' ? 40 : size === 'W' ? 24 : 14;
        const pings = (values.pings || []).slice(-most), top = Math.max(150, ...pings);
        while (bars.children.length < pings.length) bars.append(document.createElement('i'));
        while (bars.children.length > pings.length) bars.lastChild.remove();
        pings.forEach((v, i) => {
          bars.children[i].style.width = `calc(${100 / most}% - 6px)`;
          bars.children[i].style.height = Math.max(2, v / top * 100) + '%';
        });
        """;
}
