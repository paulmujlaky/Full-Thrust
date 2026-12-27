namespace FullThrust.Core.Orbits;

// Newton's method for a few unknowns, with slopes found by trying each a little further on.
public static class Root {

    // Brings every miss to within 1 of nothing. `nudge` is how far each unknown is moved for its slope, and `most` how far it may go at once. A miss of null is a guess that leads nowhere.
    public static double[]? Find(Func<double[], double[]?> miss, double[] start, double[] nudge, double[] most, int tries = 25) {

        var at = (double[])start.Clone();
        var off = miss(at);

        for (var i = 0; i < tries && off is not null; i++) {

            if (Size(off) < 1) {

                return at;

            }

            var slopes = new double[at.Length, at.Length + 1];

            for (var u = 0; u < at.Length; u++) {

                var moved = (double[])at.Clone();

                moved[u] += nudge[u];

                if (miss(moved) is not { } other) {

                    return null;

                }

                for (var r = 0; r < at.Length; r++) {

                    slopes[r, u] = (other[r] - off[r]) / nudge[u];

                }

            }

            for (var r = 0; r < at.Length; r++) {

                slopes[r, at.Length] = -off[r];

            }

            if (Eliminate(slopes) is not { } step) {

                return null;

            }

            // No unknown further than it may go, and half as far again and again while that makes things worse.
            var share = 1.0;

            for (var u = 0; u < at.Length; u++) {

                share = Math.Min(share, most[u] / Math.Max(Math.Abs(step[u]), 1e-300));

            }

            var better = false;

            for (var half = 0; half < 8 && !better; half++, share /= 2) {

                var next = new double[at.Length];

                for (var u = 0; u < at.Length; u++) {

                    next[u] = at[u] + step[u] * share;

                }

                if (miss(next) is { } found && Size(found) < Size(off)) {

                    (at, off, better) = (next, found, true);

                }

            }

            if (!better) {

                return null;

            }

        }

        return off is not null && Size(off) < 1 ? at : null;

    }

    private static double Size(double[] values) {

        var sum = 0.0;

        foreach (var value in values) {

            sum += value * value;

        }

        return Math.Sqrt(sum);

    }

    // Solves the equations in the rows, the last column being what they come to.
    private static double[]? Eliminate(double[,] rows) {

        var count = rows.GetLength(0);

        for (var c = 0; c < count; c++) {

            var best = c;

            for (var r = c + 1; r < count; r++) {

                best = Math.Abs(rows[r, c]) > Math.Abs(rows[best, c]) ? r : best;

            }

            if (Math.Abs(rows[best, c]) < 1e-300) {

                return null;

            }

            for (var k = c; k <= count; k++) {

                (rows[c, k], rows[best, k]) = (rows[best, k], rows[c, k]);

            }

            for (var r = 0; r < count; r++) {

                var share = r == c ? 0 : rows[r, c] / rows[c, c];

                for (var k = c; share != 0 && k <= count; k++) {

                    rows[r, k] -= rows[c, k] * share;

                }

            }

        }

        var found = new double[count];

        for (var r = 0; r < count; r++) {

            found[r] = rows[r, count] / rows[r, r];

        }

        return found;

    }

}
