// WorldSessions (2026-12-20, user): one small, mostly transparent box in a chart corner naming the trading-session
// phase we are in (NY Morning / NY Lunch / NY Afternoon, Europe ..., Asia ...), the time in ET and PT, and the next phase.
// Same names and rules as analysis/research/scripts/market_sessions.py (the single source; keep the two in step).
// Each region's rule is in its exchange's own time zone, so the DST weeks (US / UK / Japan) come out right.
// Clock = NinjaTrader's (Core.Globals.Now), so Playback shows the replay time. Draws nothing on the price scale.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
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

		// zone, start, end (minutes after local midnight, end exclusive), name -- checked in order, NY first
		private struct Rule { public int Zone; public int A; public int B; public string Name; }
		private static readonly Rule[] Rules =
		{
			R(0, 9, 30, 12, 0, "NY Morning"), R(0, 12, 0, 13, 30, "NY Lunch"), R(0, 13, 30, 16, 0, "NY Afternoon"),
			R(0, 16, 0, 17, 0, "NY After Hours"), R(0, 17, 0, 18, 0, "CME Break"),
			R(1, 8, 0, 12, 0, "Europe Morning"), R(1, 12, 0, 13, 0, "Europe Lunch"), R(1, 13, 0, 24, 0, "Europe Afternoon / NY Pre-Market"),
			R(2, 9, 0, 11, 30, "Asia Morning"), R(2, 11, 30, 13, 0, "Asia Lunch"), R(2, 13, 0, 16, 0, "Asia Afternoon"),
		};
		private static Rule R(int z, int ah, int am, int bh, int bm, string n) { return new Rule { Zone = z, A = ah * 60 + am, B = bh * 60 + bm, Name = n }; }

		private DispatcherTimer timer;
		private int cacheMinute = -1;
		private string cacheNow = "", cacheNext = "";
		private DateTime cacheUtc;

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
			}
			else if (State == State.Historical)
			{
				if (ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() =>
					{
						timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };   // repaint when no ticks come in
						timer.Tick += (s, e) => { if (ChartControl != null) ChartControl.InvalidateVisual(); };
						timer.Start();
					});
			}
			else if (State == State.Terminated)
			{
				if (timer != null && ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() => { if (timer != null) { timer.Stop(); timer = null; } });
			}
		}

		protected override void OnBarUpdate() { }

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
				DateTime lt = TimeZoneInfo.ConvertTimeFromUtc(utc, r.Zone == 0 ? TzNy : r.Zone == 1 ? TzLdn : TzTky);
				int m = lt.Hour * 60 + lt.Minute;
				if (m >= r.A && m < r.B)
				{
					if (r.Zone == 1 && r.A == 13 * 60 && h >= 9 * 60 + 30) continue;   // Europe Afternoon only until the NY open
					return r.Name;
				}
			}
			DateTime tk = TimeZoneInfo.ConvertTimeFromUtc(utc, TzTky);
			return tk.Hour >= 16 ? "Pre-London" : "Globex Open";
		}

		/// <summary>The phase now (NinjaTrader clock), for strategies / loggers.</summary>
		[Browsable(false), XmlIgnore]
		public string SessionName { get { return PhaseAt(NowUtc()); } }

		private static DateTime NowUtc()
		{
			DateTime now = NinjaTrader.Core.Globals.Now;   // NinjaTrader's time zone (replay time under Playback)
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
			DateTime utc = NowUtc();
			Refresh(utc);
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy), pt = TimeZoneInfo.ConvertTimeFromUtc(utc, TzPt);
			string l1 = cacheNow, l2 = et.ToString("HH:mm") + " ET · " + pt.ToString("HH:mm") + " PT", l3 = ShowNext ? cacheNext : "";

			var fac = NinjaTrader.Core.Globals.DirectWriteFactory;
			using (var fBig = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, FontSize + 1))
			using (var fSmall = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", FontSize - 2))
			using (var t1 = new SharpDX.DirectWrite.TextLayout(fac, l1, fBig, 600, 50))
			using (var t2 = new SharpDX.DirectWrite.TextLayout(fac, l2, fSmall, 600, 50))
			using (var t3 = new SharpDX.DirectWrite.TextLayout(fac, l3, fSmall, 600, 50))
			{
				float pad = 8, gap = 2, accentW = 3;
				float w = Math.Max(t1.Metrics.Width, Math.Max(t2.Metrics.Width, l3.Length > 0 ? t3.Metrics.Width : 0)) + pad * 2 + accentW + 4;
				float h = t1.Metrics.Height + gap + t2.Metrics.Height + (l3.Length > 0 ? gap + t3.Metrics.Height : 0) + pad * 2;
				float margin = 10;
				bool right = Corner == BoxCorner.TopRight || Corner == BoxCorner.BottomRight, top = Corner == BoxCorner.TopRight || Corner == BoxCorner.TopLeft;
				float x = right ? ChartPanel.X + ChartPanel.W - w - margin : ChartPanel.X + margin;
				float y = top ? ChartPanel.Y + OffsetY : ChartPanel.Y + ChartPanel.H - h - OffsetY;

				var acc = Accent(l1);
				var aa = RenderTarget.AntialiasMode;
				RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
				using (var bg = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.08f, 0.09f, 0.11f, BoxOpacity / 100f)))
				using (var edge = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(1f, 1f, 1f, 0.08f)))
				using (var bar = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(acc.R / 255f, acc.G / 255f, acc.B / 255f, 0.85f)))
				using (var main = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.93f, 0.94f, 0.96f, 0.92f)))
				using (var dim = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.80f, 0.82f, 0.86f, 0.70f)))
				{
					var rr = new SharpDX.Direct2D1.RoundedRectangle { Rect = new SharpDX.RectangleF(x, y, w, h), RadiusX = 6, RadiusY = 6 };
					RenderTarget.FillRoundedRectangle(rr, bg);
					RenderTarget.DrawRoundedRectangle(rr, edge, 1f);
					RenderTarget.FillRectangle(new SharpDX.RectangleF(x + pad - 2, y + pad + 1, accentW, h - pad * 2 - 2), bar);
					float tx = x + pad + accentW + 4, ty = y + pad;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t1, main); ty += t1.Metrics.Height + gap;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t2, dim); ty += t2.Metrics.Height + gap;
					if (l3.Length > 0) RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t3, dim);
				}
				RenderTarget.AntialiasMode = aa;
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
