# NinjaTrader Strategies

Automated trading strategies for [NinjaTrader 8](https://ninjatrader.com/), written in C# (NinjaScript).

| Strategy | What it does |
|---|---|
| [EmaRejectionExecution](Strategies/EmaRejectionExecution.cs) | Detects price rejecting (or bouncing off) an EMA with lower-high / higher-low structure, then works a limit order that rides the EMA, with an on-chart dashboard and an AUTO on/off switch. |
| [DeltaConfluence](Indicators/DeltaConfluence.cs) (indicator) | Cumulative delta candles with EMAs, delta swing structure and price/delta divergence; optional per-bar CSV logger for offline backtests. |
| [BarLogger](Indicators/BarLogger.cs) (indicator) | Writes every closed bar of a chart (OHLCV, US Eastern time) to one CSV, for long-history research such as daily-bias tests. |
| [KeyEmas](Indicators/KeyEmas.cs) (indicator) | EMA 55 thick teal, amber while flat (the chop magnet, same flat test as WorldSessions), EMA 200 2 px lavender, 55 / 200 tags at the right edge. Replaced the two plain EMAs on the 377 chart 12-21. |
| [WorldSessions](Indicators/WorldSessions.cs) (indicator) | Small corner box: the trading-session phase now (NY / Europe / Asia morning, lunch, afternoon), ET + PT time, the next phase, local time and open/lunch/closed for Tokyo, HK/China, London and New York, and price vs the Globex VWAP, the EMA and the opening range. |

> **Disclaimer:** this is personal project code shared for educational and portfolio purposes. It is not financial advice. Futures trading carries substantial risk of loss. Test in a simulation account first.

---

## EmaRejectionExecution

Built for NQ / MNQ index futures on fast execution charts (377-tick, 1-min, 3-min). It reads the signal from one instrument and can execute on another, e.g. NQ data with orders on the MNQ micro contract.

### Setup detection

**Short (rejection):**
1. **Test:** a bar's high reaches the EMA. It is still a test when:
   - the wick goes through the EMA by up to *Max wick pierce*, or
   - the bar closes over the EMA by up to *Close-over tolerance*.
2. **Rejection:** within a few bars, a bar closes back under the EMA by at least *Reject close*.
3. **Setup:** *Required rejections* (default 2) in a row, each with a **lower high** than the last.
4. **Invalidation:** any of these cancels the setup:
   - a close over the EMA beyond the tolerance
   - a wick through it beyond the max pierce
   - too many closes in a row over the EMA
   - the rejections getting older than the lookback

**Long (bounce)** is the mirror image, with bounces making **higher lows**.

### Order management

| | Behaviour |
|---|---|
| **Entry** | Limit at EMA − offset (short) / EMA + offset (long). It is moved with the EMA every bar, and only placed while it can rest a minimum distance away from the market, so it never fills instantly. |
| **Stop** | Fixed points from the fill (default 25). You can drag it tighter; if you drag it further away, it snaps back. |
| **Target** | The setup's lower low (short) / higher high (long) plus a buffer, never closer than a minimum R-multiple (default 1:1). It extends with the leg until you drag it; wherever you drop it, it stays. |
| **Split targets** | Disabled for now: every NinjaTrader lock-up was a split trade. To be rebuilt as one entry with a strategy-managed partial exit. With 2+ contracts: two entry limits at the same price. Half exits at TP1 (default 1R), the runner at the leg target; both share the locked stop, and the runner's stop moves to breakeven after TP1 (optional). Each TP can be dragged on its own. |
| **Profit lock** | Off by default. When on, at +30 pts the stop moves to +12 pts (both configurable). |
| **Automation** | Stays armed and takes every new setup until a full stop-loss hit (configurable), or until you switch it off. |
| **Day limits** | Optional daily stop ($), max losing trades and max trades. A trade is only taken if its full stop keeps the day inside the daily stop; once a limit is hit, AUTO turns off for the day. |

### Dashboard

![EmaRejectionExecution dashboard on an NQ chart executing on MNQ](docs/images/dashboard.png)

A panel on the chart shows:
- the EMA value and slope
- the rejection / bounce count on each side, with its structure
- the planned entry, stop, target and R:R
- the order status and the last event

The buttons are:
- **AUTO ON/OFF**
- **Direction** (Both / Long / Short)
- **FLAT+OFF**: cancels the order, closes the position and turns AUTO off
- **BUY @EMA / SELL @EMA**: forces a setup on that side

Every event (orders, fills, drags, chop, auto on/off) is also written to `Documents\NinjaTrader 8\log\EmaRejection.yyyyMMdd.txt`, so a session can be reviewed after a restart. Each closed trade is added to `Documents\NinjaTrader 8\analysis\trades.csv` (size, entry, stop, target, exit, P&L, R, MAE/MFE), and `analysis\levels.txt` holds the current levels (prior session, overnight, VWAP, trend, chop) for the agents.

### Design notes

- **No repainting.** Setup logic runs only on closed bars. The bar index is offset correctly between historical and realtime processing, so backtest and live behaviour match.
- **Multi-instrument execution.** Orders are routed to a secondary data series. *Execute on micro* maps NQ→MNQ, ES→MES and so on, keeping the contract month.
- **Managed orders.** Per-entry stops and targets. The live target is updated with `SetProfitTarget`, and a manual change to it is detected in `OnOrderUpdate`.
- **Thread-safe UI.** The WPF controls are updated through the chart dispatcher. Button clicks are routed into the strategy's own thread with `TriggerCustomEvent`.
- **Safe defaults.** It starts disarmed, only trades on realtime data when on a chart, and is always armed in the Strategy Analyzer so it can be backtested.

### Install

1. Copy `Strategies/EmaRejectionExecution.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open **New → NinjaScript Editor** and press **F5** to compile.
3. Add it to a chart: **right-click → Strategies → EmaRejectionExecution**. Use a **Sim101** account first.

### Testing approach

1. **Watch mode** (AUTO off): check that the setup markers match a manual read of the chart.
2. **Market Replay (Playback):** check order placement, EMA tracking, cancellation, the profit lock and auto-disarm.
3. **Strategy Analyzer:** backtest on tick data with high fill resolution.
4. **Live Sim101** before any funded account.

---

## DeltaConfluence (indicator)

Cumulative delta (volume traded at the ask minus volume at the bid), drawn as candles in a panel under price. History comes from a 1-tick series it loads itself, with the bid/ask stored for every trade (same method as the CumDelta indicator), or from Tick Replay (bid/ask for every trade) via *Delta source*.

- **EMAs** 21 / 55 on the delta close.
- **Delta swings:** confirmed after a reversal of *N* x the average delta bar range. Green dot = delta higher low, red = lower high.
- **Divergence:** price makes an equal or lower swing low (swing size = a share of the session VWAP SD) while delta's low there is higher. Cyan triangle; magenta for the bearish mirror.
- **Flags for strategies** (set on bar close, +1 / -1 / 0): `EmaState`, `HlState`, `Divergence`, `PriceHlState` (price higher low / lower high, same swing method) and `DeltaVsEma` (delta above / below its fast EMA).
- **Logger** (off by default): one CSV per day in `Documents\NinjaTrader 8\analysis\bars\` with OHLCV, session VWAP and SD, EMA, delta OHLC, the delta EMAs and the flags. Only sessions that start while loaded are written; reloading the chart rewrites a day instead of duplicating it.

The flags are logged first and are not filters: they become one only if the data shows they help.

## BarLogger (indicator)

Writes every closed bar of the chart's series to `Documents\NinjaTrader 8\analysis\history\<instrument>_<bar type>.csv` (e.g. `NQ_1Minute.csv`, `NQ_1Day.csv`) with columns `date_et,time_et,open,high,low,close,volume`. Intraday times are bar close times in US Eastern (DST handled); daily bars keep their session date and leave the time blank. Each load replaces the file.

- Use the continuous contract `NQ ##-##` with *Merge policy: Merge back adjusted* (Tools > Options > Market data), or every roll shows up as a fake gap.
- Set *Days to load* on the data series to the history wanted (e.g. 10 years daily, 3 years 1-minute). The output window prints the bar count and date range once loading finishes.

## WorldSessions (indicator)

One mostly transparent box in a chart corner (top right by default) that names the session phase we are in:

| Phase | Rule (exchange time) | ET (winter) |
|---|---|---|
| Globex Open | after the 18:00 ET reopen, until Tokyo opens | 18:00-19:00 |
| Asia Morning | Tokyo 09:00-11:30 JST | 19:00-21:30 |
| Asia Lunch | Tokyo's break (11:30 JST) until Hong Kong and Shanghai reopen (13:00 local) | 21:30-00:00 |
| Asia Afternoon | Hong Kong 13:00-16:00 HKT | 00:00-03:00 |
| Pre-London | Hong Kong closed, London not open (rarely: HK's close meets the London open) | - |
| Europe Morning / Lunch | London 08:00-12:00 / 12:00-13:00 GMT | 03:00-07:00 / 07:00-08:00 |
| Europe Afternoon / NY Pre-Market | London 13:00 GMT until the NY open | 08:00-09:30 |
| NY Morning / Lunch / Afternoon | 09:30-12:00 / 12:00-13:30 / 13:30-16:00 ET | same |
| NY After Hours / CME Break | 16:00-17:00 / 17:00-18:00 ET | same |

Each rule is evaluated in its exchange's own time zone, so the weeks when the US and Europe change clocks on different dates come out right. The clock is NinjaTrader's, so Playback shows the replay time. Below that, local time and status (open / lunch / pre-market / closed) for Tokyo, HK/China (one line: Hong Kong's hours cover Shanghai's), London and New York. Then (from the GFX2 dashboard idea): price vs the Globex VWAP (resets at 18:00 ET), vs the EMA (50 chart bars by default), and the trend against the 09:30:00-09:30:30 ET opening range (green = above the range and both lines, white = mixed, grey = inside). Settings: corner, opacity, font size, distance from the edge, exchange clocks on/off, EMA period, opening-range times. The EMA is on the chart's own bars, so it differs between a 377-tick and a 5-minute chart; the VWAP and the trend row do not.

**Warnings (2026-12-21)**, under the phase, turning the title and accent bar amber or red. Awareness only, never a block (the 11-09 study, `analysis/research/2026-11-09_chop_tf.md`, found an EMA-cross chop flag does not separate good from bad entries):
- **LUNCH**: weekdays 11:30-13:30 ET (the trading rule's low-volume window, wider than the NY Lunch phase).
- **CHOP, EMA 55 magnet**: over the last 30 min of chart bars, closes crossed the EMA 55 at least 2 times, price is within 20 pts of it and the EMA moved at most 10 pts (flat). Held 10 min after the last hit, off 09:30-09:45 ET. Tuned on NQ 377-tick 2026-10-05 to 12-21: on about 14% of RTH bars (4 crosses: 13%, but it dropped out while price still hugged the flat EMA). Without the flat-EMA condition it fires most of the day. On 12-21 it switched on at 13:19 ET. Click the box to collapse it to the headline + ET/PT time. Tuned for 377-tick; on 5-min bars it fires less often.
- **Range row**: position in today's RTH range after 10:30 ET; amber MID (equilibrium) in the middle 50%.

The same names and rules live in Python in the analytics repo (`market_sessions.py`), which tags trade cards and trade logs; keep the two in step.

Save NinjaScript files with Windows (CRLF) line endings: with mixed endings NinjaTrader does not find its generated-code region and appends a second one on the next compile (CS0111 / CS0102 errors).

## Agents

`.claude/agents/` holds Claude Code agents for this repo: code-reviewer, debugger, strategy-analyst, risk-manager and market-regime. They share the facts in [docs/trading-context.md](docs/trading-context.md). Code makes every live trading decision; the agents work offline.

`tools/run-agent.ps1` runs a scheduled job headless and saves the result to `Documents\NinjaTrader 8\analysis\briefs\`:
- **premarket** (weekdays): levels, news and regime brief
- **review** (weekdays, after the close): session review and one lesson
- **weekly** (Saturday): roll-up with at most one proposed change

Register them in Windows Task Scheduler with `tools/register-agent-tasks.ps1` (`-Remove` to delete). They run only while you are logged on, with read-only tools: no job can write, edit or run code. The script passes files in and appends the review's lesson itself.

The same script also schedules `tools/context_sheet.py` (plain Python, no agent) at 6:25 and 7:31 PT on weekdays. It reads BarLogger's NQ 1-minute export and writes `briefs\<date>-context.md`: prior-day and overnight levels, the initial balance, and the market profile hit rates that held up on 2021-2026 data, with a long/short/no lean. Context only: as stand-alone entries these stats did not beat costs. Needs NinjaTrader open with BarLogger on the 1-min NQ chart; `--at "YYYY-MM-DD HH:MM"` replays a past morning.

## Development workflow

- `main`: stable, tested releases (tagged, e.g. `v1.0.0`).
- `develop`: where finished features are combined and tested.
- `feature/<name>`: one branch per change, merged into `develop` through a reviewed pull request.

Both `main` and `develop` are protected, so changes land only through pull requests.

## License

[MIT](LICENSE)
