// Compile with src/Bends.cs, src/FingerDimensions.cs, /platform:x64 and the SW interops.
// Tests exercise geometry only. No CAD document or running SW server is needed.
using System;
using System.Collections.Generic;
using System.Linq;
using SwDesk;
using V = SwDesk.Bends.V;
using Skin = SwDesk.Bends.Skin;
using Contact = SwDesk.Bends.Contact;
using Fold = SwDesk.Bends.Fold;
using Span = SwDesk.Bends.FingerSpan;
using Line = SwDesk.Bends.Line;

internal static class BendChecks
{
    const double T = .002, R = .005;
    static int checks;
    static readonly V X = new V(1, 0), Y = new V(0, 1), Z = new V(0, 0, 1);

    static void Require(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        checks++;
    }
    static void Near(double actual, double expected, string label)
    {
        Require(Math.Abs(actual - expected) < 1e-9, label + " actual " + actual + " expected " + expected);
    }

    static Skin Make(bool outer, V a, V b)
    {
        var s = new Skin { Axis = Z, Centre = new V(), Radius = outer ? R : R - T, Feature = "SMBaseFlange" };
        s.Sides.Add(new Contact { Radial = a, Low = -.02, High = .02, Exterior = outer });
        s.Sides.Add(new Contact { Radial = b, Low = -.02, High = .02, Exterior = outer });
        return s;
    }

    static Fold Shape(double includedDegrees)
    {
        double turn = Math.PI - includedDegrees * Math.PI / 180;
        V n = new V(Math.Cos(turn), Math.Sin(turn));
        var outer = Make(true, X, n);
        var inner = Make(false, n, X);
        outer.Arc = inner.Arc = turn;
        return Bends.Resolve(inner, outer, T);
    }

    static void Geometry()
    {
        Fold l = Shape(90);
        Require(l != null && l.Square, "right bend recognized");
        Require(l.Sharp.Near(new V(R, R)), "outer virtual intersection");
        Require(l.Ray[0].Near(Y * -1) && l.Ray[1].Near(X * -1), "external rays");
        Near((new V(R, -.045) - l.Sharp).Dot(l.Ray[0]), .05, "outer height, not tangent length");
        Require(!Shape(89.999).Square && !Shape(90.001).Square, "small non-right angles are retained");
        foreach (double degrees in new double[] { 15, 30, 45, 60, 75, 105, 120, 135, 150, 165 })
        {
            Fold joint = Shape(degrees);
            double radians = degrees * Math.PI / 180;
            Require(joint != null && !joint.Square, "ordinary oblique bend");
            Near(joint.Angle, radians, "interior included angle");
            Near(joint.Sharp.Y, R / Math.Tan(radians / 2), "outside setback");
            Near((new V(R, -.04) - joint.Sharp).Dot(joint.Ray[0]), .04 + R / Math.Tan(radians / 2), "oblique outside length");
        }
        Require(Shape(0) == null && Shape(180) == null, "parallel and folded-flat legs");
        Skin rolled = Make(true, X, Y);
        rolled.Arc = 1.5 * Math.PI;
        Require(Bends.Resolve(rolled, Make(false, X, Y), T) == null, "reflex arc not interpreted as 90 degrees");
    }

    static void RejectLookalikes()
    {
        Skin main = Make(true, X, Y), other = Make(false, X, Y);
        Require(Bends.Pair(main, other, T), "two coaxial skins");
        Require(!Bends.Pair(main, other, T * .9), "wrong thickness");
        other.Centre = X * .001;
        Require(!Bends.Pair(main, other, T), "unrelated centre");
        other.Centre = new V(); other.Axis = X;
        Require(!Bends.Pair(main, other, T), "orthogonal cylinder");
        other.Axis = Z; other.Sides[0].Exterior = true;
        Require(!Bends.Pair(main, other, T), "surface normal mismatch");
        other = Make(false, Y, X * -1);
        Require(!Bends.Pair(main, other, T), "different angular sector");
        other = Make(false, X, Y); other.Sides[0].Low = .03; other.Sides[0].High = .04;
        Require(!Bends.Pair(main, other, T), "disjoint axial range");
        other.Sides.Clear();
        Require(!Bends.Pair(main, other, T), "through hole with no tangent planes");
        other = Make(false, X, Y); other.Sides.RemoveAt(1);
        Require(!Bends.Pair(main, other, T), "single tangent fillet");
        other = Make(false, X, Y);
        foreach (Skin s in new[] { main, other })
            foreach (Contact side in s.Sides) { side.Low = 0; side.High = T; }
        Require(!Bends.Pair(main, other, T), "planar annular notch machined across sheet thickness");
        Require(!Bends.SameSpan(0, .04, .01, .05, 1e-6), "equal lengths at different stations");
        Require(Bends.SameSpan(-.01, .02, .02, -.01, 1e-6), "reverse selection order");
    }

    static V Cross(V a, V b)
    {
        return new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }

    static void RepeatedTabs()
    {
        Fold first = Shape(90), next = Shape(90);
        next.Sharp = next.Sharp + Z * .021; // same line, different station along its axis
        double[] lengths = { .03, .0469464 };
        bool[] free = { true, false };
        Require(Bends.SameProfile(first, next, lengths, lengths, free, free), "collinear tabs share a visible profile");
        Require(!Bends.SameProfile(first, next, lengths, new[]{.031,.0469464}, free, free), "unequal return depths must remain separate");
        Require(!Bends.SameProfile(first, next, lengths, lengths, free, new[]{true,true}), "free edge and adjacent bend differ");
        next.Ray[0] = first.Ray[1]; next.Ray[1] = first.Ray[0];
        Require(Bends.SameProfile(first, next, lengths, new[]{.0469464,.03}, free, new[]{false,true}), "edge enumeration may reverse");
        next.Sharp = next.Sharp + Y * .001;
        Require(!Bends.SameProfile(first, next, lengths, new[]{.0469464,.03}, free, new[]{false,true}), "offset axes are not a repeated tab");
        Require(!Bends.SameProfile(first, Shape(89.95), lengths, lengths, free, free), "different formed angles");
        Require(!Bends.SameProfile(first, first, lengths, new[]{.03,Double.NaN}, free, free), "missing endpoint cannot be covered by a neighbour");
        Require(Bends.SameStations(new V(), Y * .03, Y, X * .06, X * .06 + Y * .03, Y),
                "equal-height U legs need independent terminal witnesses");
        Require(!Bends.SameStations(new V(), Y * .03, Y, X * .06, X * .06 + Y * .031, Y),
                "unequal-height U legs have separate span signatures");
        Require(!Bends.SameStations(new V(), Y * .03, Y, new V(), X * .03, X), "orthogonal legs of equal length");
        Near(Bends.NextLane(.249, true, new List<double> { .266 }), .258, "short dimension inside overall");
        Near(Bends.NextLane(.179, true, new List<double> { .188 }), .196, "avoid thickness annotation at same station");
        Near(Bends.NextLane(.173, false, new List<double> { .164,.156 }), .148, "consecutive lanes below");
        // 1:2, outer radius 4 mm, 45-degree return with a 40 mm leg.
        // The right witness of the physical span passes through the nominal
        // 9 mm dimension lane. Verify that the label and both tips move clear.
        V start = new V(.15, .12), end = start - (X + Y).Unit() * .020;
        V normal = (X - Y).Unit(), mid = (start + end) * .5;
        double extreme = start.X - .002 * Math.Sqrt(2);
        var blockers = new List<V[]> { new[] { new V(extreme, .118), new V(extreme, .075) } };
        V text = Bends.ObliqueLane(start, end, normal, blockers);
        Require(text.X - extreme >= .0065, "avoid acute envelope through oblique text");
        Require((text - mid + end).X - extreme >= .002, "arrow clears overall extension");
        Require((text - mid).Parallel(normal), "oblique lane stays centred");
        blockers[0] = new[] { new V(extreme, .099), new V(extreme, .077) };
        Near((Bends.ObliqueLane(start, end, normal, blockers) - mid).Length, .009, "finite segment beyond label");
        blockers[0] = new[] { start, start };
        Near((Bends.ObliqueLane(start, end, normal, blockers) - mid).Length, .009, "zero-length display segment");
    }

    static void FingerGeometry()
    {
        Fold a = Shape(90), b = Shape(90);
        b.Outer.Centre = b.Outer.Centre + Z * .012;
        V tmp = b.Ray[0]; b.Ray[0] = b.Ray[1]; b.Ray[1] = tmp;
        Require(Bends.SameFingerBend(a, b), "split bend, opposite side enumeration");
        b.Outer.Centre = b.Outer.Centre + X * .001;
        Require(!Bends.SameFingerBend(a, b), "parallel stepped flange is not another finger");
        Require(!Bends.SameFingerBend(a, Shape(60)), "no cross-fold grouping by axis alone");
        Require(Bends.FingerBoundaries(new[] { new Span(1, 0, .02), new Span(2, .02, .03) }).Length == 2,
            "touching faces do not make a cut");
        Require(Bends.FingerBoundaries(new[] { new Span(1, 0, .02), new Span(2, .0200002, .03) }).Length == 2,
            "sub-tolerance gap");
        Require(Bends.FingerBoundaries(new[] { new Span(1, 0, .02), new Span(2, .019, .03) }) == null,
            "overlap requires review");
        Require(Bends.FingerBoundaries(new[] { new Span(1, 0, .03), new Span(2, 0, .03) }) == null,
            "common uncut web is not a second set of tips");
        Require(Bends.FingerBoundaries(new[] { new Span(1, 0, .02), new Span(2, .03, Double.NaN) }) == null,
            "unknown cap");
        var two = Bends.FingerBoundaries(new[] { new Span(4, .022, .04), new Span(3, 0, .02) });
        Require(two.Length == 4 && two[0].Number == 3 && two[2].Number == 4, "unsorted fingers");
        var real = new Line { A = new V(.03, .005, .02), B = new V(.002, .005, .02) };
        var same = new Line { A = real.B, B = real.A };
        var otherSkin = new Line { A = real.A + Y * .002, B = real.B + Y * .002 };
        var shortEdge = new Line { A = real.A - X * .005, B = real.B };
        Require(Bends.FingerRim(real, Z, X, .02, .03), "physical rim reaches tip");
        Require(Bends.FingerRim(same, Z, X, .02, .03), "reversed physical rim");
        Require(!Bends.FingerRim(null, Z, X, .02, .03), "missing edge");
        Require(!Bends.FingerRim(shortEdge, Z, X, .02, .03), "tangent or cutout inset from tip");
        Require(!Bends.FingerRim(real, Z, X, .022, .03), "different gap boundary");
        Require(!Bends.FingerRim(new Line { A = real.A, B = real.B + Z * .0001 }, Z, X, .02, .03),
            "tapered finger cannot be measured as a constant station");
        Require(!Bends.FingerWitness(two[1], real, new V(), Z, false), "absent model rim is not proof");
        two[1].Rim.Add(real);
        Require(Bends.FingerWitness(two[1], same, new V(), Z, false), "reopened witness in reverse order");
        Require(!Bends.FingerWitness(two[1], otherSkin, new V(), Z, false), "projected coincident but unrelated edge");
        Require(Bends.FingerWitness(two[1], null, real.A, Z, false), "real end vertex");
        Require(!Bends.FingerWitness(two[1], null, otherSkin.A, Z, false), "unrelated vertex at equal station");
        Require(Bends.FingerWitness(two[1], otherSkin, new V(), Z, true), "body extreme may be called out on the web");
        bool horizontal;
        Require(Bends.FingerProjection(Y * -1, X, out horizontal) && !horizontal, "2012-sm side view, vertical spacing");
        Require(Bends.FingerProjection(X, Y * -1, out horizontal) && horizontal, "horizontal spacing");
        Require(!Bends.FingerProjection(Z, X, out horizontal), "end-on section has no axial width");
        Require(!Bends.FingerProjection(X, Z, out horizontal), "view along fingers has no visible side length");
        Require(!Bends.FingerProjection(Y, (X + Z).Unit(), out horizontal), "foreshortened fingers");
        Require(!Bends.FingerProjection((X + Y).Unit(), (Y - X).Unit(), out horizontal), "rotated paper axes");
        Require(Bends.FingerDirection(true, true, -1, .011, .013) == -1, "prefer lower physical datum");
        Require(Bends.FingerDirection(true, true, .5, .012, .026) == -1, "avoid short first label on scaled drawing");
        Require(Bends.FingerDirection(true, false, -1, .012, .026) == 1, "opposite outer edge not visible");
        Require(Bends.FingerDirection(false, false, 1, .012, .026) == 0, "no material datum");
    }

    static void FingerReview()
    {
        // Public 2012-sm, reopened view 3. RD1 is the original overall, RD2-7
        // are the six native edge-to-edge readings. Translate the model axis to
        // a non-zero origin so values alone cannot identify a physical witness.
        double lo = -.023, hi = lo + .0570441539094656;
        double[] offsets = { .0125916411757909, .0150578396086631, .0283753111461733,
                             .0389799644075241, .0481871052235805, .0508999234997400 };
        var marks = Bends.FingerBoundaries(new[] {
            new Span(6, hi - offsets[0], hi), new Span(5, hi - offsets[2], hi - offsets[1]),
            new Span(3, lo, hi - offsets[5]), new Span(4, hi - offsets[4], hi - offsets[3]) });
        Require(Bends.FingerDirection(true, true, -1, marks[1].Station - marks[0].Station,
            marks[7].Station - marks[6].Station) == -1, "2012-sm negative projected Z selects lower datum");
        Array.Reverse(marks);
        Require(marks.Length == 8 && marks[0].Number == 6 && marks.Last().Number == 3, "four physical tips");
        Require(Bends.FingerInsideArrows(marks, 1, 6, 1) && Bends.FingerInsideArrows(marks, 2, 6, 1),
            "first short pair uses inside arrows to clear the next witness line");
        Require(!Bends.FingerInsideArrows(marks, 1, 6, .5), "shorter scaled span cannot fit both arrowheads");
        Require(!Bends.FingerInsideArrows(marks, 6, 6, 1), "keep long dimensions at template defaults");
        var links = new List<double[]> { new[] { lo, hi, hi - lo } };
        bool[] covered = Bends.FingerCovered(marks, links);
        Require(covered[0] && covered.Last() && covered.Count(x => !x) == 6, "overall alone leaves six boundaries");
        var occupied = new List<double> { .073 };
        for (int i = 1; i <= 6; ++i)
        {
            double lane = Bends.FingerLane(.179, true, .28, occupied);
            Near(lane, .188 + (i - 1) * .008, "unique right-side lane " + i);
            occupied.Add(lane);
            Near(hi - marks[i].Station, offsets[i - 1], "physical model witness " + i);
            links.Add(new[] { marks[i].Station, hi, offsets[i - 1] });
        }
        Require(Bends.FingerCovered(marks, links).All(x => x), "six real baselines plus existing overall");
        Require(Double.IsNaN(Bends.FingerLane(.179, true, .231, occupied)), "no lane through a neighbouring view");
        Near(Bends.FingerLane(.179, true, .231, new List<double> { .192 }), .204, "off-grid label blocks two lanes");
        Near(Bends.FingerLane(.173, false, .08, new List<double> { .164, .156 }), .148, "stack below or left");
        for (int i = 1; i <= 6; ++i)
        {
            double[] dropped = links[i];
            links.RemoveAt(i);
            covered = Bends.FingerCovered(marks, links);
            Require(!covered[i] && covered.Count(x => !x) == 1, "reopen reports deleted baseline " + i);
            links.Add(new[] { dropped[0] + .1, hi + .1, dropped[2] });
            Require(!Bends.FingerCovered(marks, links)[i], "same length on remote flange does not count");
            links.RemoveAt(links.Count - 1);
            links.Add(new[] { dropped[0], hi, dropped[2] + .001 });
            Require(!Bends.FingerCovered(marks, links)[i], "incorrect numeric value on matching witnesses");
            links.RemoveAt(links.Count - 1);
            links.Insert(i, dropped);
        }
        var chain = new List<double[]> { links[0], new[] { marks[1].Station, marks[2].Station,
            Math.Abs(marks[2].Station - marks[1].Station) } };
        Require(Bends.FingerCovered(marks, chain).Count(x => x) == 2, "floating gap width cannot locate a finger");
        chain.Add(links[2]);
        Require(Bends.FingerCovered(marks, chain).Count(x => x) == 4, "existing chain needs no closing dimension");
        chain.Add(new[] { marks[3].Station, lo, marks[3].Station - lo });
        Require(Bends.FingerCovered(marks, chain)[3], "opposite datum connected by overall");
    }

    static void Rotations()
    {
        Random rng = new Random(9216);
        for (int i = 0; i < 250; ++i)
        {
            V axis = new V(rng.NextDouble() - .5, rng.NextDouble() - .5, rng.NextDouble() - .5).Unit();
            V a = Cross(axis, Math.Abs(axis.X) < .9 ? X : Z).Unit();
            V tangent = Cross(axis, a).Unit();
            double turn = (.04 + rng.NextDouble() * .92) * Math.PI;
            V b = a * Math.Cos(turn) + tangent * Math.Sin(turn);
            Skin outer = Make(true, a, b), inner = Make(false, b, a);
            inner.Axis = outer.Axis = axis;
            inner.Centre = outer.Centre = (a * .5 + tangent * .32);
            Fold joint = Bends.Resolve(outer, inner, T);
            Require(joint != null, "arbitrary 3D orientation");
            Near(joint.Angle, Math.PI - turn, "angle invariant under rotation");
            Near((joint.Sharp - outer.Centre).Dot(a), R, "apex on first plane");
            Near((joint.Sharp - outer.Centre).Dot(b), R, "apex on second plane");
            Near(joint.Ray[0].Dot(a), 0, "first ray parallel to the plane");
            Near(joint.Ray[1].Dot(b), 0, "second ray parallel to the plane");
            Require(joint.Ray[0].Dot(b) < 0 && joint.Ray[1].Dot(a) < 0, "material direction");
        }
        double[] m = { 0, 1, 0, -1, 0, 0, 0, 0, 1, .08, .09, 0, .5, 0, 0, 0 };
        Require(Bends.Transform(new V(.02, .04, .03), m, false).Near(new V(.06, .10, .015)), "project with scale and translation");
        Require(Bends.Transform(X, m, true).Near(Y), "direction ignores scale and translation");
    }

    static void Envelopes()
    {
        double[] sides = { .100, .040 };
        double projected = .040 / Math.Sqrt(2);
        Fold acute = Shape(45), obtuse = Shape(135);
        double low = acute.Sharp.Y - .100;
        Require(Bends.ObliqueEnvelope(acute, sides, Y, low, R), "acute envelope reaches arc, not imaginary intersection");
        Require(Bends.ObliqueEnvelope(acute, sides, X, R - projected, R), "acute transverse projection");
        Require(!Bends.ObliqueEnvelope(acute, sides, Y, low, acute.Sharp.Y), "do not demote the actual outside leg");
        Require(!Bends.ObliqueEnvelope(acute, sides, Z, low, R), "preserve dimension along bend axis");
        Require(!Bends.ObliqueEnvelope(acute, sides, X, R - projected + .001, R + .001), "offset geometry same length");
        Require(Bends.ObliqueEnvelope(obtuse, sides, Y, obtuse.Sharp.Y - .100, obtuse.Sharp.Y + projected), "obtuse major projection");
        Require(Bends.ObliqueEnvelope(obtuse, sides, X * -1, -R, -R + projected + T / Math.Sqrt(2)), "obtuse inner cap extremum");
        Fold a = Shape(90), b = Bends.Resolve(Make(true, X * -1, Y * -1), Make(false, X * -1, Y * -1), T);
        b.Sharp = a.Sharp - X * T - Y * .034;
        low = R - .065;
        double high = R - T + .045;
        Require(Bends.ZEnvelope(a, 1, .065, b, 1, .045, X, low, high), "Z developed outer legs overlap by thickness");
        Require(Bends.ZEnvelope(b, 1, .045, a, 1, .065, X * -1, -high, -low), "Z opposite view and enumeration order");
        Require(!Bends.ZEnvelope(a, 1, .065, b, 1, .045, Y, low, high), "Z web is independent");
        Require(!Bends.ZEnvelope(a, 1, .065, b, 1, .045, X, low, high + T), "do not add free lengths without gauge");
        Require(!Bends.ZEnvelope(a, 1, .065, a, 1, .045, X, low, high), "U not treated as Z");
        Require(!Bends.ObliqueEnvelope(a, sides, X, R - .040, R), "right angle stock envelope");
        Require(!Bends.IsDerivedEnvelope(null, 2, new double[0]), "invalid input is not a derived dimension");
    }

    static Fold Elbow(V at, V first, V second)
    {
        Skin outer=Make(true,second * -1, first * -1), inner=Make(false,second * -1, first * -1);
        inner.Radius=outer.Radius-.003;
        Fold f=Bends.Resolve(outer,inner,.003);
        f.Sharp=at;
        return f;
    }
    static void ReturnedEnvelopes()
    {
        Fold l=Elbow(X*-.090,X,Y), r=Elbow(X*.090,X*-1,Y);
        Fold a=Elbow(X*-.087+Y*.098,X*-1,Y*-1), b=Elbow(X*.087+Y*.098,X,Y*-1);
        Require(Bends.ReturnedEnvelope(l,0,r,0,a,0,.033,b,0,.033,X,-.120,.120),"two returns with one gauge overlap on each side");
        Require(Bends.ReturnedEnvelope(r,0,l,0,b,0,.033,a,0,.033,X*-1,-.120,.120),"opposite view and reversed enumeration");
        Require(Bends.ReturnedEnvelope(l,0,r,0,a,0,.028,b,0,.038,X,-.115,.125),"unequal flanges");
        Require(!Bends.ReturnedEnvelope(l,0,r,0,a,0,.028,b,0,.038,X,-.120,.120),"same length at different extrema");
        Require(!Bends.ReturnedEnvelope(l,0,r,0,a,0,.033,b,0,.033,Y,0,.098),"wall height remains independent");
        Require(!Bends.ReturnedEnvelope(l,0,r,0,a,0,.033,b,0,.033,X,-.090,.090),"keep directly measured base width");
        a.Sharp=a.Sharp+X*.001;b.Sharp=b.Sharp+X*.001;
        Require(!Bends.ReturnedEnvelope(l,0,r,0,a,0,.033,b,0,.033,X,-.119,.121),"same arithmetic sum, wrong material offsets");
        l=Elbow(Y*-.003,Y,X); r=Elbow(Y*.153,Y*-1,X);
        a=Elbow(X*.033,Y*-1,X*-1); b=Elbow(Y*.150+X*.033,Y,X*-1);
        Require(Bends.ReturnedEnvelope(l,0,r,0,a,0,.016,b,0,.016,Y,-.016,.166),"second independent channel on a different axis");
        b.Inner.Radius+=.0001;
        Require(!Bends.ReturnedEnvelope(l,0,r,0,a,0,.016,b,0,.016,Y,-.016,.166),"mixed gauges cannot close the chain");
    }

    static void SideWitnesses()
    {
        V start = X * -.0992 + Z * -.0358, end = X * -.100;
        Line lower = new Line { A = X * -.115 + Y * .120 + Z * -.0358, B = X * -.115 + Z * -.0358 };
        Line upper = new Line { A = X * -.098 + Y * .11915, B = X * -.098 };
        Require(Bends.SidePair(lower,upper,Z,Y,start,end,0,.11915),"visible outer edges along common wall");
        Require(Bends.SidePair(upper,lower,Z*-1,Y,end,start,.01,.05),"reversed wall direction");
        Require(!Bends.SidePair(lower,upper,Z,Y,start,end,.1192,.120),"occluded contact outside visible rims");
        Require(!Bends.SidePair(lower,upper,Z,Y,start,end+Z*.006,0,.11915),"louver not a wall contact");
        Require(!Bends.SidePair(lower,upper,Z,Y,start+Z*.0008,end,0,.11915),"opposite thickness edge");
        Require(!Bends.SidePair(lower,upper,Z,X,start,end,0,.11915),"end view is not a side projection");
        upper.A+=X*.001;
        Require(!Bends.SidePair(lower,upper,Z,Y,start,end,0,.11915),"slanted clip is not an axial edge");
        Near(Bends.TextStation(.020,.045,.050,false),.0325,"full size middle");
        Near(Bends.TextStation(.020,.02553,.01106,true),.03453,"narrow short label above");
        Near(Bends.TextStation(.020,.0279,.0158,false),.011,"narrow short label before");
        Near(Bends.TextStation(.020,.0358,.0158,false),.0279,"larger scale restores middle");
    }

    static void MiterHeights()
    {
        Fold a=Elbow(Z*.050,Z*-1,X),b=Elbow(Z*.050+Y*.0535,Z*-1,Y*-1);
        Fold turn=Elbow(Y*.0535,X,Y*-1);
        a.Outer.Axis=a.Inner.Axis=Y;
        b.Outer.Axis=b.Inner.Axis=X;
        V baseA=Y*.052,baseB=X*.053+Y*.0535;
        Require(Bends.CommonHeight(a,0,baseA,b,0,baseB,turn),"adjacent mitered walls share extrusion stations");
        Require(!Bends.CommonHeight(a,1,baseA,b,1,baseB,turn),"keep individual lip widths");
        Require(!Bends.CommonHeight(a,0,baseA,b,0,baseB+Z*.001,turn),"different cap level");
        b.Sharp+=Z*.001;
        Require(!Bends.CommonHeight(a,0,baseA,b,0,baseB+Z*.001,turn),"equal height on shifted section");
        b.Sharp-=Z*.001;
        b.Outer.Axis=Y;
        Require(!Bends.CommonHeight(a,0,baseA,b,0,baseB,turn),"two opposite free ends insufficient");
        b.Outer.Axis=X;
        turn.Outer.Axis=Y;
        Require(!Bends.CommonHeight(a,0,baseA,b,0,baseB,turn),"unrelated bend does not connect walls");
        turn.Outer.Axis=Z;
        a.Outer.Radius+=.0002;
        Require(!Bends.CommonHeight(a,0,baseA,b,0,baseB,turn),"unequal bend geometry");
    }

    static void TangentWitnesses()
    {
        foreach (int sign in new[] {-1,1})
        foreach (bool horizontal in new[] { false,true })
        {
            V axis=horizontal ? X : Y;
            V transverse=(horizontal ? Y : X)*sign;
            double r=.00222758, station=horizontal ? -.41892039 : .57132039;
            double offset=horizontal ? .57372758 : .42132758;
            V a=axis*station+transverse*offset+Z*.30100524;
            V b=axis*station+transverse*offset+Z*.32640524;
            V centre=a+Z*r;
            var lower=new Skin { Axis=axis,Centre=centre.Without(axis),Radius=r };
            lower.Sides.Add(new Contact { Radial=Z*-1,Low=-Math.Abs(station),High=Math.Abs(station),Exterior=true });
            MustOuterTip(lower,a,centre,axis,r);
            Require(Bends.TangentSpan(a,b,Z,a.Without(axis)-transverse*r,b.Without(axis)-transverse*r),
                    "two outer contacts correctly prove return depth");
            Require(Bends.TangentSpan(b,a,Z*-1,b.Without(axis),a.Without(axis)),"reverse direction");
            Require(!Bends.TangentSpan(a,b+axis*.001,Z,a,b),"same projection at different ends");
            Require(!Bends.TangentSpan(a,b+transverse*.002,Z,a,b),"skew across walls");
            Require(!Bends.TangentSpan(a+Z*.00189738,b,Z,a,b),"inner surface instead of outer");
            Require(!Bends.TangentSpan(a,b,Z,a+Z*.002,b+Z*.002),"same length at displaced levels");
        }
    }

    static void MustOuterTip(Skin s,V a,V centre,V axis,double r)
    {
        Require(Bends.OuterTip(s,0,a,centre,axis,r),"real tangent vertex");
        Require(Bends.OuterTip(s,0,a,centre,axis*-1,r),"opposite direction of arc axis");
        Require(!Bends.OuterTip(s,0,a,centre,axis,r-.00189738),"inner radius");
        Require(!Bends.OuterTip(s,0,a,centre,Z,r),"wrong axis");
        Require(!Bends.OuterTip(s,0,a+axis*2,centre+axis*2,axis,r),"disjoint axial contact");
        Require(!Bends.OuterTip(s,0,a+Z*.001,centre+Z*.001,axis,r),"concentric-looking projection only");
        Require(!Bends.OuterTip(s,0,centre+Z*r,centre,axis,r),"opposite pole");
        s.Sides[0].Exterior=false;
        Require(!Bends.OuterTip(s,0,a,centre,axis,r),"inward facing surface");
    }

    public static int Main()
    {
        Geometry();
        RejectLookalikes();
        RepeatedTabs();
        FingerGeometry();
        FingerReview();
        Envelopes();
        ReturnedEnvelopes();
        SideWitnesses();
        MiterHeights();
        TangentWitnesses();
        Rotations();
        Console.WriteLine("Bend geometry: {0} assertions passed.", checks);
        return 0;
    }
}
