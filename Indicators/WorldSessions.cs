// WorldSessions (2026-12-20, user): one small, mostly transparent box in a chart corner naming the trading-session
// phase we are in (NY Morning / NY Lunch / NY Afternoon, Europe ..., Asia ...), the time in ET and PT, and the next phase.
// Exchange clocks: Tokyo, Hong Kong, Shanghai, London, New York local time + open / lunch / closed.
// Context rows (from GFX2): price vs the Globex VWAP (18:00 ET reset), vs the EMA, and the 09:30:00-09:30:30 ET opening-range trend.
// Warnings (12-21): LUNCH 11:30-13:30 ET and CHOP (EMA 55 magnet) under the phase; Range row = position in today's RTH range.
// Same names and rules as analysis/research/scripts/market_sessions.py (the single source; keep the two in step).
// Each region's rule is in its exchange's own time zone, so the DST weeks (US / UK / Japan) come out right.
// Clock = the replay clock (PlaybackAdapter.NowEst) while Playback is connected (12-21: Core.Globals.Now stayed on the wall
// clock in Playback), else NinjaTrader's clock. The time row says REPLAY then. Draws nothing on the price scale.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public class WorldSessions : Indicator
	{
		public enum BoxCorner { TopRight, TopLeft, BottomRight, BottomLeft }

		private static readonly TimeZoneInfo TzNy = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
		private static readonly TimeZoneInfo TzLdn = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
		private static readonly TimeZoneInfo TzTky = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
		private static readonly TimeZoneInfo TzPt = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
		private static readonly TimeZoneInfo TzHk = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");   // UTC+8, no DST: Hong Kong + Shanghai

		// zone, start, end (minutes after local midnight, end exclusive), name -- checked in order, NY first
		private struct Rule { public int Zone; public int A; public int B; public string Name; }
		private static readonly Rule[] Rules =
		{
			R(0, 9, 30, 12, 0, "NY Morning"), R(0, 12, 0, 13, 30, "NY Lunch"), R(0, 13, 30, 16, 0, "NY Afternoon"),
			R(0, 16, 0, 17, 0, "NY After Hours"), R(0, 17, 0, 18, 0, "CME Break"),
			R(1, 8, 0, 12, 0, "Europe Morning"), R(1, 12, 0, 13, 0, "Europe Lunch"), R(1, 13, 0, 24, 0, "Europe Afternoon / NY Pre-Market"),
			// 12-21 (user): lunch = Tokyo's break (11:30 JST) until Hong Kong + Shanghai reopen (13:00 local = 14:00 JST);
			// afternoon = until Hong Kong closes (16:00 HKT = 03:00 ET in winter, the London open)
			R(2, 9, 0, 11, 30, "Asia Morning"), R(2, 11, 30, 14, 0, "Asia Lunch"), R(3, 13, 0, 16, 0, "Asia Afternoon"),
		};
		private static TimeZoneInfo Zone(int z) { return z == 0 ? TzNy : z == 1 ? TzLdn : z == 2 ? TzTky : TzHk; }

		// exchange clocks: name, zone, regular sessions in local minutes (two = lunch between); holidays not handled
		private struct Exch { public string Name; public int Zone; public int[] S; }
		private static readonly Exch[] Exchanges =
		{
			new Exch { Name = "Tokyo", Zone = 2, S = new[] { 540, 690, 750, 930 } },        // 09:00-11:30, 12:30-15:30
			// 12-21 (user): one line for Hong Kong + Shanghai (same clock; HK's 09:30-12:00 / 13:00-16:00 covers Shanghai's 09:30-11:30 / 13:00-15:00)
			new Exch { Name = "HK/China", Zone = 3, S = new[] { 570, 720, 780, 960 } },
			new Exch { Name = "London", Zone = 1, S = new[] { 480, 990 } },                 // 08:00-16:30
			new Exch { Name = "New York", Zone = 0, S = new[] { 570, 960 } },               // 09:30-16:00 (pre-market from 04:00)
		};

		/// <summary>Local time + status ("open", "lunch", "pre-market", "closed") of each exchange (same as market_sessions.exchange_status).</summary>
		public static System.Collections.Generic.List<Tuple<string, string, string>> ExchangeStatus(DateTime utc)
		{
			var o = new System.Collections.Generic.List<Tuple<string, string, string>>();
			foreach (Exch x in Exchanges)
			{
				DateTime lt = TimeZoneInfo.ConvertTimeFromUtc(utc, Zone(x.Zone));
				int m = lt.Hour * 60 + lt.Minute;
				string st = "closed";
				if (lt.DayOfWeek != DayOfWeek.Saturday && lt.DayOfWeek != DayOfWeek.Sunday)
				{
					if ((m >= x.S[0] && m < x.S[1]) || (x.S.Length > 2 && m >= x.S[2] && m < x.S[3])) st = "open";
					else if (x.S.Length > 2 && m >= x.S[1] && m < x.S[2]) st = "lunch";
					else if (x.Zone == 0 && m >= 240 && m < 570) st = "pre-market";
				}
				o.Add(Tuple.Create(x.Name, lt.ToString("HH:mm"), st));
			}
			return o;
		}
		private static Rule R(int z, int ah, int am, int bh, int bm, string n) { return new Rule { Zone = z, A = ah * 60 + am, B = bh * 60 + bm, Name = n }; }

		private DispatcherTimer timer;

		// 12-21 (user): click the box to collapse it to the headline + ET/PT line (warnings still colour the headline)
		private bool mouseHooked;
		private SharpDX.RectangleF boxRel;   // last drawn box, relative to the chart panel's top-left
		private void OnChartMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
		{
			if (ChartControl == null || ChartPanel == null || boxRel.Width <= 0) return;
			System.Windows.Point p = e.GetPosition(ChartPanel as System.Windows.IInputElement);
			float px = (float)ChartingExtensions.ConvertToHorizontalPixels(p.X, ChartControl.PresentationSource);
			float py = (float)ChartingExtensions.ConvertToVerticalPixels(p.Y, ChartControl.PresentationSource);
			if (px < boxRel.Left || px > boxRel.Right || py < boxRel.Top || py > boxRel.Bottom) return;
			Collapsed = !Collapsed;
			cacheMinute = -1;
			e.Handled = true;
			ChartControl.InvalidateVisual();
		}
		private int cacheMinute = -1;
		private string cacheNow = "", cacheNext = "";
		private DateTime cacheUtc;

		// context rows (2026-12-20, user: what GFX2 shows) -- Globex VWAP, EMA, opening-range trend
		private EMA ema;
		private double vCumPV, vCumV, vBarPV, vBarV;
		private DateTime vSession = DateTime.MinValue;
		private double ctxClose, ctxVwap, ctxEma, orH, orL, orHToday, orLToday;
		private bool ctxReady;

		// warnings (2026-12-21, user: traded chop around a flat EMA 55 at 13:19 ET, lunch). Awareness only: the 11-09 study
		// (research/2026-11-09_chop_tf.md) found an EMA-cross flag doesn't separate good from bad entries, so it never blocks.
		// CHOP tuned on 377t NQ 2026-10-05..12-21 (scratch tune_chop.py): over the last ChopMinutes, closes crossed the EMA
		// >= ChopCrosses times, price within ChopDistance pts of it and the EMA moved <= ChopSlope pts (flat). Defaults 2 / 20 / 10:
		// ~14% of RTH bars (4 crosses: ~13%, but it dropped out mid-chop); on 13:19 ET to the close of the 12-21 chop. Held ChopHoldMinutes after the last hit; off 09:30-09:45 ET.
		private EMA chopEma;
		private readonly System.Collections.Generic.List<DateTime> cTime = new System.Collections.Generic.List<DateTime>();
		private readonly System.Collections.Generic.List<int> cSide = new System.Collections.Generic.List<int>(), cCross = new System.Collections.Generic.List<int>();
		private readonly System.Collections.Generic.List<double> cEma = new System.Collections.Generic.List<double>();
		private int cJ0;
		private DateTime chopLastHit = DateTime.MinValue, chopBarTime = DateTime.MinValue;
		private int chopX; private double chopDist;
		private double rthHi, rthLo; private DateTime rthDate = DateTime.MinValue; private bool rthAfterIb;
		private DateTime rthStart;   // chart time of the first RTH bar (left end of the range levels)
		// 12-22 (user): the fib follows the session -- Asia (Tokyo 09:00 to Hong Kong 16:00 local), London (08:00 London to
		// the NY open), NY (RTH 09:30-16:00 ET) -- each from its own range so far; the last one stays until the next starts.
		private double fHi, fLo; private DateTime fStart; private string fName = "", fKey = "";

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Small corner box: the trading-session phase now (NY / Europe / Asia), ET + PT time and the next phase.";
				Name = "WorldSessions";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				Corner = BoxCorner.TopRight;
				BoxOpacity = 35;
				FontSize = 12;
				ShowNext = true;
				OffsetY = 30;
				ShowContext = true;
				EmaPeriod = 55;
				OrStartEt = 93000;
				OrEndEt = 93030;
				ShowClocks = true;
				ShowWarnings = true;
				ShowFibLevels = true;   // 12-21: on by default (user: same fibs on every chart)
				ShowSessionFibs = true; // 12-22: Asia / London fibs too
				HideClosedMinutes = 60;
				LunchStartEt = 1130;
				LunchEndEt = 1330;
				ChopEmaPeriod = 55;
				ChopMinutes = 30;
				ChopCrosses = 2;   // 12-21 pm: was 4; went quiet while price still hugged a flat EMA (14:33 ET)
				ChopDistance = 20;
				ChopSlope = 10;
				ChopHoldMinutes = 10;
			}
			else if (State == State.Configure)
			{
				if (ShowContext) AddDataSeries(BarsPeriodType.Second, 30);   // opening range, like GFX2
			}
			else if (State == State.DataLoaded)
			{
				if (ShowContext) ema = EMA(Closes[0], EmaPeriod);
				if (ShowWarnings) chopEma = ShowContext && EmaPeriod == ChopEmaPeriod ? ema : EMA(Closes[0], ChopEmaPeriod);
			}
			else if (State == State.Historical)
			{
				if (ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() =>
					{
						timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };   // repaint when no ticks come in
						timer.Tick += (s, e) => { if (ChartControl != null) ChartControl.InvalidateVisual(); };
						timer.Start();
						if (!mouseHooked && ChartControl != null) { ChartControl.MouseLeftButtonDown += OnChartMouseDown; mouseHooked = true; }
					});
			}
			else if (State == State.Terminated)
			{
				if (timer != null && ChartControl != null)
				{
					var cc = ChartControl;
					cc.Dispatcher.InvokeAsync(() =>
					{
						if (timer != null) { timer.Stop(); timer = null; }
						if (mouseHooked) { cc.MouseLeftButtonDown -= OnChartMouseDown; mouseHooked = false; }
					});
				}
			}
		}

		private static DateTime ToEt(DateTime chartTime)
		{
			return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, TzNy);
		}

		protected override void OnBarUpdate()
		{
			if (BarsInProgress == 0 && ShowWarnings && chopEma != null) UpdateWarnings();
			if (!ShowContext) return;
			if (BarsInProgress == 1)
			{
				// GFX2's opening range, in ET: the 30-s bar(s) ending inside (OrStartEt, OrEndEt]; kept until the next open
				if (CurrentBars[1] < 1) return;
				int t0 = ToTime(ToEt(Times[1][0])), t1 = ToTime(ToEt(Times[1][1]));
				bool in0 = t0 > OrStartEt && t0 <= OrEndEt, in1 = t1 > OrStartEt && t1 <= OrEndEt;
				if (in0)
				{
					if (!in1) { orHToday = Highs[1][0]; orLToday = Lows[1][0]; }
					else { orHToday = Math.Max(orHToday, Highs[1][0]); orLToday = Math.Min(orLToday, Lows[1][0]); }
				}
				else if (in1) { orH = orHToday; orL = orLToday; }
				return;
			}
			if (BarsInProgress != 0 || CurrentBars[0] < 1) return;
			// Globex VWAP: resets at the 18:00 ET reopen (GFX2 reset at the chart's midnight = 03:00 ET here)
			DateTime et = ToEt(Time[0]);
			DateTime sess = et.Hour >= 18 ? et.Date.AddDays(1) : et.Date;
			if (IsFirstTickOfBar)
			{
				vCumPV += vBarPV; vCumV += vBarV; vBarPV = 0; vBarV = 0;   // commit the bar that just closed
				if (sess != vSession) { vCumPV = 0; vCumV = 0; vSession = sess; }
			}
			vBarPV = (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
			vBarV = Volume[0];
			ctxVwap = vCumV + vBarV > 0 ? (vCumPV + vBarPV) / (vCumV + vBarV) : 0;
			ctxEma = CurrentBars[0] >= EmaPeriod ? ema[0] : 0;
			ctxClose = Close[0];
			ctxReady = true;
		}

		// CHOP (EMA magnet) state on the chart's own bars + today's RTH range (for the mid-range / equilibrium read)
		private void UpdateWarnings()
		{
			int i = CurrentBars[0];
			DateTime t = Time[0];
			double c = Close[0], e = chopEma[0];
			int side = c >= e ? 1 : -1;
			if (cTime.Count == i) { cTime.Add(t); cSide.Add(side); cCross.Add(0); cEma.Add(e); }
			else if (cTime.Count == i + 1) { cTime[i] = t; cSide[i] = side; cEma[i] = e; }
			else return;
			cCross[i] = i == 0 ? 0 : cCross[i - 1] + (cSide[i] != cSide[i - 1] ? 1 : 0);
			DateTime from = t.AddMinutes(-ChopMinutes);
			if (cJ0 > i) cJ0 = i;
			while (cJ0 < i && cTime[cJ0] < from) cJ0++;
			chopX = cCross[i] - cCross[Math.Max(cJ0, 1) - 1];
			chopDist = c - e;
			DateTime et = ToEt(t);
			int hm = et.Hour * 100 + et.Minute;
			bool weekday = et.DayOfWeek != DayOfWeek.Saturday && et.DayOfWeek != DayOfWeek.Sunday;
			bool openSkip = hm >= 930 && hm < 945;   // the EMA still carries the overnight level
			if (i >= ChopEmaPeriod && !openSkip && chopX >= ChopCrosses && Math.Abs(chopDist) <= ChopDistance && Math.Abs(e - cEma[cJ0]) <= ChopSlope)
				chopLastHit = t;
			chopBarTime = t;
			// 12-23: the RTH / session fib goes by the bar's START: a 5-min bar stamped 09:30 is 09:25-09:30 (pre-open) and its
			// high made the 5-min chart's RTH range wider than the 377-tick chart's (Sniper's Alley levels 12 pts apart)
			DateTime ts = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? t.AddMinutes(-BarsPeriod.Value)
				: BarsPeriod.BarsPeriodType == BarsPeriodType.Second ? t.AddSeconds(-BarsPeriod.Value) : t;
			DateTime ets = ToEt(ts);
			int hms = ets.Hour * 100 + ets.Minute;
			bool wkS = ets.DayOfWeek != DayOfWeek.Saturday && ets.DayOfWeek != DayOfWeek.Sunday;
			if (wkS && hms >= 930 && hms < 1600)
			{
				if (ets.Date != rthDate) { rthDate = ets.Date; rthHi = High[0]; rthLo = Low[0]; rthStart = Time[0]; }
				else { rthHi = Math.Max(rthHi, High[0]); rthLo = Math.Min(rthLo, Low[0]); }
			}
			string fs, fk;
			if (FibSessionOf(ts, out fs, out fk))
			{
				if (fk != fKey) { fKey = fk; fName = fs; fHi = High[0]; fLo = Low[0]; fStart = t; }
				else { fHi = Math.Max(fHi, High[0]); fLo = Math.Min(fLo, Low[0]); }
			}
			// 12-23: share the fib this chart draws with RiskBackstop (Sniper's Alley short -> breakeven after the first target)
			if (State == State.Realtime)
			{
				bool fs2 = ShowSessionFibs && fKey != "";
				double fh = fs2 ? fHi : rthHi, fl = fs2 ? fLo : rthLo;
				// rank: a tick chart (the 377, the one traded from) wins over a minute chart, which wins over the rest
				int rank = BarsPeriod.BarsPeriodType == BarsPeriodType.Tick ? 0 : BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value <= 1 ? 1 : 2;
				if (fh > fl) NinjaTrader.NinjaScript.AddOns.PlaybookRules.PublishFib(Instrument.MasterInstrument.Name, ReplayData(), fs2 ? fName : "RTH", fl, fh, rank);
			}
			rthAfterIb = weekday && et.Date == rthDate && hm >= 1030 && hm < 1600;   // range is only meaningful after the first hour
			wClose = c;
		}
		private double wClose;

		// replay data? (same test as TradePlanPanel: replay chart, or Playback is the only connection up)
		private bool ReplayData()
		{
			if (Bars != null && Bars.IsInReplayMode) return true;
			var pc = NinjaTrader.Cbi.Connection.PlaybackConnection;
			if (pc == null || pc.Status != NinjaTrader.Cbi.ConnectionStatus.Connected) return false;
			lock (NinjaTrader.Cbi.Connection.Connections)
				foreach (var c in NinjaTrader.Cbi.Connection.Connections)
					if (c != pc && c.Status == NinjaTrader.Cbi.ConnectionStatus.Connected) return false;
			return true;
		}

		/// <summary>12-22: which session's fib a bar (chart time) extends: "RTH" (NY 09:30-16:00 ET), "LDN" (London 08:00 to the
		/// NY open), "ASIA" (12-23: from the Globex open 18:00 ET = 15:00 PT, so the Globex hour's swing is in it, to the Hong Kong close 16:00 HKT = 17:00 JST);
		/// key = name + local (Tokyo) date. False between sessions / weekends.</summary>
		private static bool FibSessionOf(DateTime chartTime, out string name, out string key)
		{
			name = key = null;
			DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo);
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy), ldn = TimeZoneInfo.ConvertTimeFromUtc(utc, TzLdn), tky = TimeZoneInfo.ConvertTimeFromUtc(utc, TzTky);
			int hm = et.Hour * 100 + et.Minute, lm = ldn.Hour * 60 + ldn.Minute, tm = tky.Hour * 60 + tky.Minute;
			Func<DateTime, bool> wk = d => d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday;
			if (wk(et) && hm >= 930 && hm < 1600) name = "RTH";
			else if (wk(ldn) && lm >= 8 * 60 && et.Date == ldn.Date && hm < 930) name = "LDN";
			else if ((hm >= 1800 && et.DayOfWeek != DayOfWeek.Friday && et.DayOfWeek != DayOfWeek.Saturday) || (hm < 930 && wk(tky) && tm < 17 * 60)) name = "ASIA";
			else return false;
			key = name + (name == "RTH" ? et : name == "LDN" ? ldn : tky).ToString("yyyyMMdd");
			return true;
		}

		// 12-21 (user): today's RTH range as fib retracement levels, the same range the Range row measures. 0 = RTH low,
		// 100 = RTH high; 23.6 / 38.2 / 50 (EQ) / 61.8, and 76.4-78.6 shaded = "Sniper's Alley". From the RTH open to the right edge.
		private static readonly double[] FibLv = { 0, 0.236, 0.382, 0.5, 0.618, 0.764, 0.786, 1 };
		private void DrawRangeLevels(ChartControl cc, ChartScale cs)
		{
			bool sess = ShowSessionFibs && fKey != "";
			double hi = sess ? fHi : rthHi, lo = sess ? fLo : rthLo;
			string tag = sess ? fName : "RTH";
			if (!(hi > lo) || (!sess && rthDate == DateTime.MinValue)) return;
			float left = ChartPanel.X, right = ChartPanel.X + ChartPanel.W;
			float x0 = Math.Max(left, cc.GetXByTime(sess ? fStart : rthStart));
			if (x0 >= right - 40) return;
			double span = hi - lo;
			Func<double, float> y = p => (float)cs.GetYByValue(lo + span * p);
			var ci = System.Globalization.CultureInfo.InvariantCulture;
			var aa = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;
			using (var alley = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.00f, 0.82f, 0.78f, 0.12f)))
			using (var alleyB = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.00f, 0.82f, 0.78f, 0.85f)))
			using (var edgeB = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.80f, 0.82f, 0.88f, 0.75f)))
			using (var fibB = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.75f, 0.30f, 0.65f)))
			using (var midB = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.75f, 0.30f, 0.95f)))
			using (var dash = new SharpDX.Direct2D1.StrokeStyle(RenderTarget.Factory, new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = SharpDX.Direct2D1.DashStyle.Dash }))
			using (var fac = new SharpDX.DirectWrite.Factory())
			using (var f = new SharpDX.DirectWrite.TextFormat(fac, "Consolas", SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, Math.Max(9, FontSize - 1)))
			{
				float ya = y(0.764), yb = y(0.786);
				RenderTarget.FillRectangle(new SharpDX.RectangleF(x0, Math.Min(ya, yb), right - x0, Math.Max(1f, Math.Abs(ya - yb))), alley);
				foreach (double l in FibLv)
				{
					float yy = y(l);
					if (yy < ChartPanel.Y || yy > ChartPanel.Y + ChartPanel.H) continue;
					bool edge = l == 0 || l == 1, mid = l == 0.5, sniper = l == 0.764 || l == 0.786;
					var b = edge ? edgeB : sniper ? alleyB : mid ? midB : fibB;
					RenderTarget.DrawLine(new SharpDX.Vector2(x0, yy), new SharpDX.Vector2(right, yy), b, mid ? 1.5f : 1f, edge || sniper ? null : dash);
					if (l == 0.764) continue;   // one label for the band, on its 78.6 edge
					string name = l == 0 ? tag + " L 0%" : l == 1 ? tag + " H 100%" : l == 0.5 ? "50% EQ" : l == 0.786 ? "SNIPER'S ALLEY 76.4-78.6%" : (l * 100).ToString("0.0", ci) + "%";
					if (tag != "RTH" && l > 0 && l < 1) name = tag + " " + name;
					string txt = name + "  " + (lo + span * l).ToString("0.##", ci);
					using (var tl = new SharpDX.DirectWrite.TextLayout(fac, txt, f, 400, 24))
						RenderTarget.DrawTextLayout(new SharpDX.Vector2(right - tl.Metrics.Width - 8, (sniper ? Math.Min(ya, yb) : yy) - tl.Metrics.Height - 1), tl, b);
				}
			}
			RenderTarget.AntialiasMode = aa;
		}

		private bool ChopOn { get { return ShowWarnings && chopLastHit != DateTime.MinValue && (chopBarTime - chopLastHit).TotalMinutes <= ChopHoldMinutes; } }

		/// <summary>Position in today's RTH range, 0..1 (-1 before 10:30 ET / outside RTH).</summary>
		private double RangePos { get { return ShowWarnings && rthAfterIb && rthHi > rthLo ? (wClose - rthLo) / (rthHi - rthLo) : -1; } }

		/// <summary>Session phase at a UTC moment (same rules as market_sessions.phase).</summary>
		public static string PhaseAt(DateTime utc)
		{
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy);
			int h = et.Hour * 60 + et.Minute;
			DayOfWeek wd = et.DayOfWeek;
			if (wd == DayOfWeek.Saturday || (wd == DayOfWeek.Sunday && h < 18 * 60) || (wd == DayOfWeek.Friday && h >= 17 * 60))
				return "Weekend";
			foreach (Rule r in Rules)
			{
				DateTime lt = TimeZoneInfo.ConvertTimeFromUtc(utc, Zone(r.Zone));
				int m = lt.Hour * 60 + lt.Minute;
				if (m >= r.A && m < r.B)
				{
					if (r.Zone == 1 && r.A == 13 * 60 && h >= 9 * 60 + 30) continue;   // Europe Afternoon only until the NY open
					return r.Name;
				}
			}
			DateTime hk = TimeZoneInfo.ConvertTimeFromUtc(utc, TzHk);
			return hk.Hour >= 16 ? "Pre-London" : "Globex Open";   // Hong Kong closed, London not open / before Tokyo opens
		}

		/// <summary>The phase now (NinjaTrader clock), for strategies / loggers.</summary>
		[Browsable(false), XmlIgnore]
		public string SessionName { get { return PhaseAt(NowUtc()); } }

		// Playback's own clock, US Eastern. Reflection, never a hard reference (NinjaTrader compiles every script into one assembly:
		// an adapter API change must not break the whole build). Same member the bridge reads (NT8Bridge.Playback.cs).
		private static System.Reflection.PropertyInfo replayNowEst;
		private static bool replayResolved;
		private static bool replayOn;   // the last NowUtc() came from the replay clock
		private static DateTime? ReplayUtc()
		{
			try
			{
				var pc = NinjaTrader.Cbi.Connection.PlaybackConnection;
				if (pc == null || pc.Status != NinjaTrader.Cbi.ConnectionStatus.Connected) return null;
				if (!replayResolved)
				{
					replayResolved = true;
					Type t = typeof(NinjaTrader.Cbi.Connection).Assembly.GetType("NinjaTrader.Adapter.PlaybackAdapter", false);
					if (t != null)
						replayNowEst = t.GetProperty("NowEst", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
				}
				if (replayNowEst == null) return null;
				DateTime est = (DateTime)replayNowEst.GetValue(null);
				if (est.Year < 2000 || est.Year > 2090) return null;   // nothing loaded reads 2099-12-01
				return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(est, DateTimeKind.Unspecified), TzNy);
			}
			catch { return null; }
		}

		private static DateTime NowUtc()
		{
			DateTime? r = ReplayUtc();
			replayOn = r.HasValue;
			if (r.HasValue) return r.Value;
			DateTime now = NinjaTrader.Core.Globals.Now;   // NinjaTrader's time zone
			return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(now, DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo);
		}

		private void Refresh(DateTime utc)
		{
			int minute = (int)(utc.Ticks / TimeSpan.TicksPerMinute);
			if (minute == cacheMinute) return;
			cacheMinute = minute; cacheUtc = utc;
			cacheNow = PhaseAt(utc);
			cacheNext = "";
			DateTime start = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);
			for (int i = 1; i <= 3 * 24 * 60; i++)   // first minute with another phase, up to 3 days (weekend)
			{
				string p = PhaseAt(start.AddMinutes(i));
				if (p != cacheNow)
				{
					TimeSpan d = start.AddMinutes(i) - utc;
					int hh = (int)d.TotalHours, mm = (int)Math.Ceiling(d.TotalMinutes - hh * 60);
					if (mm == 60) { hh++; mm = 0; }
					cacheNext = p + " in " + (hh > 0 ? hh + "h" + mm.ToString("00") + "m" : mm + "m");
					break;
				}
			}
		}

		// Exchange clock rows, rebuilt once a minute. 12-21 (user): an exchange closed for over HideClosedMinutes is dropped
		// (New York always stays); while dropped, it comes back as an amber "opens in Xm" heads-up in the hour before it opens.
		private int clockMinute = -1;
		private System.Collections.Generic.List<Tuple<string, int>> clockRows = new System.Collections.Generic.List<Tuple<string, int>>();
		private System.Collections.Generic.List<Tuple<string, int>> ClockRows(DateTime utc)
		{
			int minute = (int)(utc.Ticks / TimeSpan.TicksPerMinute);
			if (minute == clockMinute) return clockRows;
			clockMinute = minute;
			var rowsOut = new System.Collections.Generic.List<Tuple<string, int>>();
			var now = ExchangeStatus(utc);
			var before = ExchangeStatus(utc.AddMinutes(-HideClosedMinutes));
			int ahead = 60;
			var future = new System.Collections.Generic.List<System.Collections.Generic.List<Tuple<string, string, string>>>();
			for (int m = 1; m <= ahead; m++) future.Add(ExchangeStatus(utc.AddMinutes(m)));
			for (int k = 0; k < now.Count; k++)
			{
				var c = now[k];
				bool hidden = c.Item1 != "New York" && HideClosedMinutes > 0 && c.Item3 == "closed" && before[k].Item3 == "closed";
				if (!hidden)
				{
					rowsOut.Add(Tuple.Create(c.Item1.PadRight(10) + c.Item2 + "  " + c.Item3,
						c.Item3 == "open" ? 0 : c.Item3 == "lunch" ? 4 : c.Item3 == "pre-market" ? 5 : 3));
					continue;
				}
				for (int m = 1; m <= future.Count; m++)
					if (future[m - 1][k].Item3 == "open")
					{
						rowsOut.Add(Tuple.Create(c.Item1.PadRight(10) + "opens in " + m + "m", 4));
						break;
					}
			}
			clockRows = rowsOut;
			return clockRows;
		}

		private static System.Windows.Media.Color Accent(string p)
		{
			if (p.StartsWith("NY")) return System.Windows.Media.Color.FromRgb(240, 160, 60);
			if (p.StartsWith("Europe")) return System.Windows.Media.Color.FromRgb(90, 150, 240);
			if (p.StartsWith("Asia")) return System.Windows.Media.Color.FromRgb(60, 200, 170);
			return System.Windows.Media.Color.FromRgb(150, 150, 150);
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartPanel == null) return;
			if (ShowFibLevels && ShowWarnings) DrawRangeLevels(chartControl, chartScale);
			DateTime utc = NowUtc();
			Refresh(utc);
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy), pt = TimeZoneInfo.ConvertTimeFromUtc(utc, TzPt);
			string l1 = cacheNow, l2 = et.ToString("HH:mm") + " ET · " + pt.ToString("HH:mm") + " PT" + (replayOn ? "  REPLAY " + et.ToString("MM-dd") : ""), l3 = ShowNext ? cacheNext : "";
			// rows: text + colour (0 green, 1 red, 2 white, 3 grey, 4 amber, 5 dim, -1 = separator line)
			var rows = new System.Collections.Generic.List<Tuple<string, int>>();
			// warnings first, right under the phase (12-21, user's payout-killer rules)
			int etHm = et.Hour * 100 + et.Minute;
			bool lunch = ShowWarnings && et.DayOfWeek != DayOfWeek.Saturday && et.DayOfWeek != DayOfWeek.Sunday && etHm >= LunchStartEt && etHm < LunchEndEt;
			bool chop = ChopOn;
			double rp = RangePos;
			bool mid = rp >= 0.25 && rp <= 0.75;
			if (lunch || chop)
			{
				rows.Add(Tuple.Create(" ", -1));
				if (chop) rows.Add(Tuple.Create("⚠ CHOP   EMA " + ChopEmaPeriod + " magnet", 1));
				if (lunch) rows.Add(Tuple.Create("⚠ LUNCH  low vol to " + (LunchEndEt / 100) + ":" + (LunchEndEt % 100).ToString("00"), 4));
			}
			if (ShowClocks)
			{
				rows.Add(Tuple.Create(" ", -1));
				rows.AddRange(ClockRows(utc));
			}
			if (ShowContext && ctxReady)
			{
				rows.Add(Tuple.Create(" ", -1));
				double c = ctxClose;
				bool aV = ctxVwap > 0 && c > ctxVwap, aE = ctxEma > 0 && c > ctxEma;
				if (ctxVwap > 0) rows.Add(Tuple.Create("VWAP     " + (aV ? "\u25B2 Above  " : "\u25BC Below  ") + (c - ctxVwap).ToString("+0;-0"), aV ? 0 : 1));
				if (ctxEma > 0) rows.Add(Tuple.Create("EMA " + EmaPeriod + "   " + (aE ? "\u25B2 Above  " : "\u25BC Below  ") + (c - ctxEma).ToString("+0;-0"), aE ? 0 : 1));
				string tr; int tc;
				if (orH <= 0 || orL <= 0) { tr = "NEUTRAL (no OR yet)"; tc = 3; }
				// 12-21: BULLISH / BEARISH only when VWAP and the EMA agree with the OR break; else MIXED (11-23: a 258-pt 30-s OR
				// left price "BEARISH" while above VWAP and the EMA)
				else if (c > orH) { bool all = aE && aV; tr = all ? "BULLISH" : "MIXED (above OR)"; tc = all ? 0 : 2; }
				else if (c < orL) { bool all = !aE && !aV; tr = all ? "BEARISH" : "MIXED (below OR)"; tc = all ? 1 : 2; }
				else { tr = "NEUTRAL (inside OR)"; tc = 3; }
				rows.Add(Tuple.Create("Trend    " + tr, tc));
			}
			if (rp >= 0)
			{
				if (!(ShowContext && ctxReady)) rows.Add(Tuple.Create(" ", -1));
				rows.Add(Tuple.Create("Range    " + (rp * 100).ToString("0") + "%  " + (mid ? "MID" : rp > 0.75 ? "top" : "bottom"), mid ? 4 : 2));
			}

			if (Collapsed)
			{
				rows.Clear(); l3 = "";
				if (chop) l1 += "  ⚠ CHOP"; else if (lunch) l1 += "  ⚠ LUNCH";
			}

			var fac = NinjaTrader.Core.Globals.DirectWriteFactory;
			using (var fBig = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, FontSize + 1))
			using (var fSmall = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", FontSize - 2))
			using (var t1 = new SharpDX.DirectWrite.TextLayout(fac, l1, fBig, 600, 50))
			using (var t2 = new SharpDX.DirectWrite.TextLayout(fac, l2, fSmall, 600, 50))
			using (var t3 = new SharpDX.DirectWrite.TextLayout(fac, l3, fSmall, 600, 50))
			using (var fRow = new SharpDX.DirectWrite.TextFormat(fac, "Consolas", FontSize - 2))
			{
				var rl = new System.Collections.Generic.List<SharpDX.DirectWrite.TextLayout>();
				foreach (var r in rows) rl.Add(new SharpDX.DirectWrite.TextLayout(fac, r.Item1, fRow, 600, 50));
				float pad = 8, gap = 2, accentW = 3, sep = 7;
				float tw = Math.Max(t1.Metrics.Width, Math.Max(t2.Metrics.Width, l3.Length > 0 ? t3.Metrics.Width : 0));
				float rh = 0;
				for (int i = 0; i < rl.Count; i++) { if (rows[i].Item2 < 0) { rh += sep; continue; } tw = Math.Max(tw, rl[i].Metrics.Width); rh += rl[i].Metrics.Height + gap; }
				float toggleW = 14;   // room for the − / + marker in the top-right corner
				float w = tw + pad * 2 + accentW + 4 + toggleW;
				float h = t1.Metrics.Height + gap + t2.Metrics.Height + (l3.Length > 0 ? gap + t3.Metrics.Height : 0) + rh + pad * 2;
				float margin = 10;
				bool right = Corner == BoxCorner.TopRight || Corner == BoxCorner.BottomRight, top = Corner == BoxCorner.TopRight || Corner == BoxCorner.TopLeft;
				float x = right ? ChartPanel.X + ChartPanel.W - w - margin : ChartPanel.X + margin;
				float y = top ? ChartPanel.Y + OffsetY : ChartPanel.Y + ChartPanel.H - h - OffsetY;

				var acc = chop ? System.Windows.Media.Color.FromRgb(240, 80, 80) : lunch ? System.Windows.Media.Color.FromRgb(245, 190, 60) : Accent(l1);
				var aa = RenderTarget.AntialiasMode;
				RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
				using (var bg = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.08f, 0.09f, 0.11f, BoxOpacity / 100f)))
				using (var edge = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(1f, 1f, 1f, 0.08f)))
				using (var bar = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(acc.R / 255f, acc.G / 255f, acc.B / 255f, 0.85f)))
				using (var main = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.93f, 0.94f, 0.96f, 0.92f)))
				using (var dim = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.80f, 0.82f, 0.86f, 0.70f)))
				using (var up = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.35f, 0.85f, 0.45f, 0.95f)))
				using (var dn = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.38f, 0.38f, 0.95f)))
				using (var grey = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.60f, 0.62f, 0.66f, 0.85f)))
				using (var amber = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.75f, 0.30f, 0.95f)))
				{
					var rr = new SharpDX.Direct2D1.RoundedRectangle { Rect = new SharpDX.RectangleF(x, y, w, h), RadiusX = 6, RadiusY = 6 };
					RenderTarget.FillRoundedRectangle(rr, bg);
					RenderTarget.DrawRoundedRectangle(rr, edge, 1f);
					boxRel = new SharpDX.RectangleF(x - ChartPanel.X, y - ChartPanel.Y, w, h);
					using (var tg = new SharpDX.DirectWrite.TextLayout(fac, Collapsed ? "+" : "−", fSmall, 20, 20))
						RenderTarget.DrawTextLayout(new SharpDX.Vector2(x + w - pad - tg.Metrics.Width, y + pad - 1), tg, dim);
					RenderTarget.FillRectangle(new SharpDX.RectangleF(x + pad - 2, y + pad + 1, accentW, h - pad * 2 - 2), bar);
					float tx = x + pad + accentW + 4, ty = y + pad;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t1, chop ? dn : lunch ? amber : main); ty += t1.Metrics.Height + gap;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t2, dim); ty += t2.Metrics.Height + gap;
					if (l3.Length > 0) { RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t3, dim); ty += t3.Metrics.Height + gap; }
					for (int i = 0; i < rl.Count; i++)
					{
						int k = rows[i].Item2;
						if (k < 0)
						{
							RenderTarget.DrawLine(new SharpDX.Vector2(tx, ty + sep / 2 - 1), new SharpDX.Vector2(x + w - pad, ty + sep / 2 - 1), edge, 1f);
							ty += sep;
							continue;
						}
						RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), rl[i], k == 0 ? up : k == 1 ? dn : k == 2 ? main : k == 4 ? amber : k == 5 ? dim : grey);
						ty += rl[i].Metrics.Height + gap;
					}
				}
				RenderTarget.AntialiasMode = aa;
				foreach (var t in rl) t.Dispose();
			}
		}

		#region Properties
		[Display(Name = "Corner", Order = 1, GroupName = "Box")]
		public BoxCorner Corner { get; set; }

		[Range(0, 100)]
		[Display(Name = "Background opacity %", Order = 2, GroupName = "Box")]
		public int BoxOpacity { get; set; }

		[Range(8, 24)]
		[Display(Name = "Font size", Order = 3, GroupName = "Box")]
		public int FontSize { get; set; }

		[Display(Name = "Show next session", Order = 4, GroupName = "Box")]
		public bool ShowNext { get; set; }

		[Range(0, 400)]
		[Display(Name = "Distance from top/bottom (px)", Order = 5, GroupName = "Box")]
		public int OffsetY { get; set; }

		[Display(Name = "Show VWAP / EMA / trend rows", Order = 1, GroupName = "Context (GFX2)")]
		public bool ShowContext { get; set; }

		[Range(2, 500)]
		[Display(Name = "EMA period (chart bars)", Order = 2, GroupName = "Context (GFX2)")]
		public int EmaPeriod { get; set; }

		[Display(Name = "Opening range start, ET (HHMMSS)", Order = 3, GroupName = "Context (GFX2)")]
		public int OrStartEt { get; set; }

		[Display(Name = "Opening range end, ET (HHMMSS)", Order = 4, GroupName = "Context (GFX2)")]
		public int OrEndEt { get; set; }

		[Display(Name = "Show exchange clocks", Order = 6, GroupName = "Box")]
		public bool ShowClocks { get; set; }

		[Range(0, 1440)]
		[Display(Name = "Hide exchanges closed longer than (min)", Description = "0 = always show every clock. New York always shows.", Order = 8, GroupName = "Box")]
		public int HideClosedMinutes { get; set; }

		[Display(Name = "Collapsed (or click the box)", Description = "Headline + ET/PT time only. Click the box on the chart to toggle; Ctrl+S the workspace to keep it.", Order = 7, GroupName = "Box")]
		public bool Collapsed { get; set; }

		[Display(Name = "Show LUNCH / CHOP warnings + range row", Order = 1, GroupName = "Warnings")]
		public bool ShowWarnings { get; set; }

		[Display(Name = "Lunch start, ET (HHMM)", Order = 2, GroupName = "Warnings")]
		public int LunchStartEt { get; set; }

		[Display(Name = "Lunch end, ET (HHMM)", Order = 3, GroupName = "Warnings")]
		public int LunchEndEt { get; set; }

		[Range(2, 500)]
		[Display(Name = "Chop EMA period (chart bars)", Order = 4, GroupName = "Warnings")]
		public int ChopEmaPeriod { get; set; }

		[Range(5, 240)]
		[Display(Name = "Chop window (minutes)", Order = 5, GroupName = "Warnings")]
		public int ChopMinutes { get; set; }

		[Range(1, 50)]
		[Display(Name = "Chop: EMA crosses in window >=", Order = 6, GroupName = "Warnings")]
		public int ChopCrosses { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Chop: price within (pts) of EMA", Order = 7, GroupName = "Warnings")]
		public double ChopDistance { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Chop: EMA moved <= (pts) in window", Order = 8, GroupName = "Warnings")]
		public double ChopSlope { get; set; }

		[Range(0, 120)]
		[Display(Name = "Chop: hold after last hit (minutes)", Order = 9, GroupName = "Warnings")]
		public int ChopHoldMinutes { get; set; }

		[Display(Name = "Draw RTH fib levels (0/23.6/38.2/50/61.8, 76.4-78.6 Sniper's Alley)", Description = "Fib retracement of today's RTH range (low = 0%, high = 100%), the range the Range row measures; 76.4-78.6% shaded. Needs the warnings on.", Order = 10, GroupName = "Warnings")]
		public bool ShowFibLevels { get; set; }

		[Display(Name = "Fib follows the session (Asia / London / NY)", Description = "12-22: outside NY hours the fib is drawn from the Asia range (Globex open 18:00 ET to the Hong Kong close 16:00 HKT; 12-23: was Tokyo 09:00) or the London range (08:00 London to the NY open), labelled ASIA / LDN. Off = always the last RTH range.", Order = 11, GroupName = "Warnings")]
		public bool ShowSessionFibs { get; set; }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private WorldSessions[] cacheWorldSessions;
		public WorldSessions WorldSessions()
		{
			return WorldSessions(Input);
		}

		public WorldSessions WorldSessions(ISeries<double> input)
		{
			if (cacheWorldSessions != null)
				for (int idx = 0; idx < cacheWorldSessions.Length; idx++)
					if (cacheWorldSessions[idx] != null &&  cacheWorldSessions[idx].EqualsInput(input))
						return cacheWorldSessions[idx];
			return CacheIndicator<WorldSessions>(new WorldSessions(), input, ref cacheWorldSessions);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.WorldSessions WorldSessions()
		{
			return indicator.WorldSessions(Input);
		}

		public Indicators.WorldSessions WorldSessions(ISeries<double> input )
		{
			return indicator.WorldSessions(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.WorldSessions WorldSessions()
		{
			return indicator.WorldSessions(Input);
		}

		public Indicators.WorldSessions WorldSessions(ISeries<double> input )
		{
			return indicator.WorldSessions(input);
		}
	}
}

#endregion
