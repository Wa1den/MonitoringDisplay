# usage-share

Мод Claude Code для карточки Claude в MonitoringDisplay. Claude Code не хранит лимиты на диске,
их отдаёт только движок модов, поэтому мод записывает их в файл
`~/.claude/usage-share/usage.json`: при старте сессии и после каждого ответа, при тех же
значениях не чаще раза в 10 минут. Установка — в [README](../../README.md#лимиты-claude):

```
/plugin install usage-share --marketplace Wa1den/MonitoringDisplay
```

A Claude Code mod for the Claude card of MonitoringDisplay. Claude Code keeps no usage limits on
disk, only the mod engine reports them, so the mod writes them to
`~/.claude/usage-share/usage.json`: at session start and after every reply, at most once in
10 minutes while the values stay the same. Installation is in the
[README](../../README.en.md#claude-limits).

```json
{ "version": 1, "updatedAt": 1796500000000,
  "fiveHour": { "pct": 34, "resetsAt": 1796507800000 },
  "sevenDay": { "pct": 61, "resetsAt": 1796760000000 } }
```

| Поле / Field | Что / What |
| --- | --- |
| `version` | 1 |
| `updatedAt` | время записи, мс Unix UTC / write time, Unix ms UTC |
| `fiveHour`, `sevenDay` | `pct` — израсходовано, % / used, %; `resetsAt` — сброс / reset, Unix ms UTC or `null`; нет окна — нет поля / no window, no field |
