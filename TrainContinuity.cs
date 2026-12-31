using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal static class TrainContinuity
{
    private static bool Agree(string left, string right)
    {
        return string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right) || left == right;
    }

    private static string Origin(RailRow row)
    {
        return !string.IsNullOrEmpty(row.Origin) ? row.Origin :
            string.IsNullOrEmpty(row.Arrival) && !string.IsNullOrEmpty(row.Departure) ? row.Station : null;
    }

    private static string Destination(RailRow row)
    {
        return !string.IsNullOrEmpty(row.Destination) ? row.Destination :
            string.IsNullOrEmpty(row.Departure) && !string.IsNullOrEmpty(row.Arrival) ? row.Station : null;
    }

    internal static bool TryParseNumber(string train, out string prefix, out int number)
    {
        train = (train ?? "").Trim().ToUpperInvariant();
        int i = 0;
        while (i < train.Length && char.IsLetter(train[i])) i++;
        prefix = train.Substring(0, i);
        return int.TryParse(train.Substring(i), NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    internal static int VariantDistance(string leftPrefix, int left, string rightPrefix, int right)
    {
        if (leftPrefix != rightPrefix) return 0;
        // Orient the difference the same way regardless of which station was opened.
        // The even number must be one below or three above the odd number.
        int evenMinusOdd = left % 2 == 0 ? left - right : right - left;
        if (evenMinusOdd == -1 || evenMinusOdd == 3) return Math.Abs(evenMinusOdd);
        return 0;
    }

    internal static bool AreVariantNumbers(string left, string right)
    {
        string leftPrefix, rightPrefix;
        int a, b;
        return TryParseNumber(left, out leftPrefix, out a) && TryParseNumber(right, out rightPrefix, out b)
            && VariantDistance(leftPrefix, a, rightPrefix, b) != 0;
    }

    // Keep possible rows until the search reaches this board from a known direction.
    // A speculative renumbering never becomes independent evidence for another number.
    internal static List<RailRow> Candidates(RailRow seed, IEnumerable<RailRow> confirmed, IEnumerable<RailRow> board)
    {
        var known = confirmed.Where(r => !r.InferredRenumbering).Select(r => r.Train)
            .Concat(new[] { seed.Train }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var exact = new List<RailRow>();
        var changed = new List<RailRow>();
        foreach (var row in board)
        {
            if (row == null || !Agree(seed.Origin, row.Origin) || !Agree(seed.Destination, row.Destination)) continue;
            bool bothIds = !string.IsNullOrEmpty(seed.TrainNo) && !string.IsNullOrEmpty(row.TrainNo);
            if (bothIds ? seed.TrainNo == row.TrainNo : known.Contains(row.Train, StringComparer.OrdinalIgnoreCase))
            {
                row.InferredRenumbering = false;
                exact.Add(row);
            }
            else if (Agree(Origin(seed), Origin(row)) && Agree(Destination(seed), Destination(row)) &&
                known.Any(number => AreVariantNumbers(number, row.Train)))
            {
                row.InferredRenumbering = true;
                changed.Add(row);
            }
        }
        return exact.Count > 0 ? exact : changed;
    }

    internal static int Clock(string time, string other)
    {
        TimeSpan parsed;
        return TimeSpan.TryParseExact(string.IsNullOrEmpty(time) ? other : time, @"hh\:mm",
            CultureInfo.InvariantCulture, out parsed) ? (int)parsed.TotalMinutes : -1;
    }

    internal static List<RailRow> Select(RailRow seed, List<RailRow> candidates, int order,
        int earlier, int later, bool bracketed)
    {
        if (candidates.Count == 0 || !candidates[0].InferredRenumbering) return candidates;
        var plausible = new List<RailRow>();
        foreach (var row in candidates)
        {
            if (plausible.Any(r => r.Train == row.Train && r.TrainNo == row.TrainNo &&
                r.Arrival == row.Arrival && r.Departure == row.Departure)) continue;
            int arrival = Clock(row.Arrival, row.Departure), departure = Clock(row.Departure, row.Arrival);
            if (arrival < 0 || departure < arrival) continue;
            if (bracketed)
            {
                // Both adjacent confirmed stops supply real times on either side of this station.
                if (earlier < 0 || arrival <= earlier || departure >= later ||
                    string.IsNullOrEmpty(row.Arrival) || string.IsNullOrEmpty(row.Departure)) continue;
                if (later - earlier > 180 &&
                    (string.IsNullOrEmpty(Origin(seed)) || Origin(seed) != Origin(row) ||
                     string.IsNullOrEmpty(Destination(seed)) || Destination(seed) != Destination(row))) continue;
            }
            else
            {
                string from = Origin(seed), to = Destination(seed);
                if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || from != Origin(row) || to != Destination(row)) continue;
                // With only one timed anchor, require two agreeing endpoints and a nearby
                // passage on the same day. A multi-hour gap cannot identify a service.
                bool forward = order >= 0 && !string.IsNullOrEmpty(row.Arrival) && later >= 0 &&
                    arrival > later && arrival - later <= 90;
                bool backward = order <= 0 && !string.IsNullOrEmpty(row.Departure) && earlier >= 0 &&
                    departure < earlier && earlier - departure <= 90;
                if (!forward && !backward) continue;
            }
            plausible.Add(row);
        }
        return plausible.Count == 1 ? plausible : new List<RailRow>();
    }
}
