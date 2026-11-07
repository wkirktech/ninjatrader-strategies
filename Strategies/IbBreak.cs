#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum IbBreakDirection { Both, LongOnly, ShortOnly }

    // Initial balance (IB) 25% rule. IB = 9:30-10:30 ET. At the close of the 10:30 ET bar:
    //   price in the top 25% of the IB -> long (the IB high breaks later on ~90% of such days);
    //   bottom 25% -> short; middle 50% -> no trade.
    // Stop = max(StopX x IB range, MinStopPts) from the fill. Target = IB level + TargetX x IB range.
    // Otherwise flat at ExitTimeEt. One trade a day. Times are converted to US Eastern, so any chart time zone works.
    // Built for 1-minute bars; must match the Python study in analysis/research/scripts/ib_filters.py.
    public class IbBreak : Strategy
    {
        private const string SigLong  = "IB_L";
        private const string SigShort = "IB_S";
        private const int RangeHistoryDays = 10;

        private TimeZoneInfo eastern;
        private DateTime dayEt = DateTime.MinValue;
        private double ibHigh, ibLow;
        private int ibBars;
        private bool tradedToday;
        private readonly Queue<double> pastRanges = new Queue<double>();   // last N complete IB ranges, oldest first

        private static readonly TimeSpan IbStart = new TimeSpan(9, 30, 0);
        private static readonly TimeSpan IbEnd   = new TimeSpan(10, 30, 0);

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description                                 = "IB 25% rule: at 10:30 ET, top quarter of the 9:30-10:30 range -> long, bottom quarter -> short. Stop and target scale with the IB range; flat by the exit time. One trade a day. Use 1-minute bars.";
                Name                                        = "IbBreak";
                Calculate                                   = Calculate.OnBarClose;
                EntriesPerDirection                         = 1;
                EntryHandling                               = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy                = true;
                ExitOnSessionCloseSeconds                   = 30;
                IsFillLimitOnTouch                          = false;
                MaximumBarsLookBack                         = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution                         = OrderFillResolution.Standard;
                Slippage                                    = 0;
                StartBehavior                               = StartBehavior.WaitUntilFlat;
                TimeInForce                                 = TimeInForce.Gtc;
                TraceOrders                                 = false;
                RealtimeErrorHandling                       = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling                          = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade                         = 1;
                IsInstantiatedOnEachOptimizationIteration   = true;

                StopX               = 0.25;
                MinStopPts          = 25;
                TargetX             = 1.0;
                ExitTimeEt          = 155900;
                Direction           = IbBreakDirection.Both;
                UseNarrowIbFilter   = false;
                Contracts           = 1;
                PrintSignals        = false;
            }
            else if (State == State.Configure)
            {
                eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");   // handles DST
            }
            else if (State == State.DataLoaded)
            {
                pastRanges.Clear();
                dayEt = DateTime.MinValue;
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;

            // NinjaTrader stamps a bar with its close time; 09:31..10:30 ET are the IB bars.
            DateTime et = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(Time[0], DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, eastern);
            TimeSpan tod = et.TimeOfDay;

            if (et.Date != dayEt)
            {
                dayEt       = et.Date;
                ibHigh      = double.MinValue;
                ibLow       = double.MaxValue;
                ibBars      = 0;
                tradedToday = false;
            }

            if (tod > IbStart && tod <= IbEnd)
            {
                ibHigh = Math.Max(ibHigh, High[0]);
                ibLow  = Math.Min(ibLow, Low[0]);
                ibBars++;
                if (tod == IbEnd)
                    OnIbComplete();
            }

            if (Position.MarketPosition != MarketPosition.Flat && tod >= ExitTimeOfDay && tod < new TimeSpan(18, 0, 0))
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("IB time exit", SigLong);
                else
                    ExitShort("IB time exit", SigShort);
            }
        }

        private void OnIbComplete()
        {
            // Same completeness rule as the Python study: allow a couple of missing 1-min bars, skip holes.
            int expectedBars = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? 60 / Math.Max(1, BarsPeriod.Value) : 0;
            double range = ibHigh - ibLow;
            if (range <= 0 || ibBars < expectedBars - 2)
                return;

            double avgRange = pastRanges.Count == RangeHistoryDays ? Average(pastRanges) : double.NaN;
            pastRanges.Enqueue(range);
            if (pastRanges.Count > RangeHistoryDays)
                pastRanges.Dequeue();

            if (tradedToday || Position.MarketPosition != MarketPosition.Flat)
                return;

            double where = (Close[0] - ibLow) / range;   // 1 = at the IB high, 0 = at the IB low
            int dir = where >= 0.75 ? 1 : where <= 0.25 ? -1 : 0;
            if (dir == 0 || (dir == 1 && Direction == IbBreakDirection.ShortOnly) || (dir == -1 && Direction == IbBreakDirection.LongOnly))
                return;
            if (UseNarrowIbFilter && (double.IsNaN(avgRange) || range >= avgRange))
                return;

            double stopPts   = Math.Max(StopX * range, MinStopPts);
            int stopTicks    = Math.Max(1, (int)Math.Round(stopPts / TickSize));
            double level     = dir == 1 ? ibHigh : ibLow;
            double target    = Instrument.MasterInstrument.RoundToTickSize(level + dir * TargetX * range);
            // Target must sit at least a tick beyond the signal price, or it would fill at once.
            target = dir == 1 ? Math.Max(target, Close[0] + TickSize) : Math.Min(target, Close[0] - TickSize);

            string sig = dir == 1 ? SigLong : SigShort;
            SetStopLoss(sig, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(sig, CalculationMode.Price, target);
            if (dir == 1)
                EnterLong(Contracts, sig);
            else
                EnterShort(Contracts, sig);
            tradedToday = true;

            if (PrintSignals)
                Print(string.Format("IBSIG {0:yyyy-MM-dd} dir {1} ib {2}-{3} range {4} pos {5:0.000} avg10 {6:0.00} signal {7} stop {8} target {9}",
                    dayEt, dir, ibLow, ibHigh, range, where, avgRange, Close[0], stopTicks * TickSize, target));
        }

        private static double Average(IEnumerable<double> xs)
        {
            double sum = 0; int n = 0;
            foreach (double x in xs) { sum += x; n++; }
            return n == 0 ? double.NaN : sum / n;
        }

        private TimeSpan ExitTimeOfDay
        {
            get { return new TimeSpan(ExitTimeEt / 10000, ExitTimeEt / 100 % 100, ExitTimeEt % 100); }
        }

        #region Properties
        [NinjaScriptProperty]
        [Range(0.01, double.MaxValue)]
        [Display(Name = "Stop (x IB range)", Description = "Stop distance from the fill as a share of today's IB range. 0.25 = a quarter of the IB.", Order = 1, GroupName = "1. Trade")]
        public double StopX { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Min stop (pts)", Description = "Floor for the stop on narrow-IB days.", Order = 2, GroupName = "1. Trade")]
        public double MinStopPts { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Target (x IB range past the level)", Description = "Target = IB high (long) / IB low (short) plus this share of the IB range. 0 = the IB level itself.", Order = 3, GroupName = "1. Trade")]
        public double TargetX { get; set; }

        [NinjaScriptProperty]
        [Range(103100, 175900)]
        [Display(Name = "Exit time (ET, HHmmss)", Description = "Flatten on the close of the bar ending at or after this time; the order fills on the next bar. 155900 = out at the 16:00 ET close.", Order = 4, GroupName = "1. Trade")]
        public int ExitTimeEt { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 5, GroupName = "1. Trade")]
        public IbBreakDirection Direction { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts", Order = 6, GroupName = "1. Trade")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Narrow IB only", Description = "Trade only when today's IB range is below the average of the previous 10 complete IBs.", Order = 1, GroupName = "2. Filter")]
        public bool UseNarrowIbFilter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Print signals", Description = "One IBSIG line per trade to the Output window, for matching against the Python study.", Order = 1, GroupName = "3. Debug")]
        public bool PrintSignals { get; set; }
        #endregion
    }
}
