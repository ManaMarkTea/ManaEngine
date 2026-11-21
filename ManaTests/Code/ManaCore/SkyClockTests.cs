using ManaCore.Graphics;
using ManaUI;

namespace ManaTests;

/// <summary>The sky's clock: hours to phases and back, holding still, running at a speed, and the wall clock.</summary>
public static class SkyClockChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var planet = new Vector4(32, 40, 32, 6_371_000);
        var side = new ManaCameraData(Matrix4x4.Identity, Matrix4x4.Identity, new Vector3(6_371_032.5f, 40, 32), 0.1f, 10_000.0f)
        {
            PrecisePosition = new ManaPosition(6_371_032.375, 40, 32)
        };
        check("the sky observer is relative to the planet centre on its side",
            ManaSky.PlanetEye(side, planet) == new Vector4((float)(1.0 + 0.375 / 6_371_000), 0, 0, 1), "");
        var south = side with { Position = new Vector3(32, -6_370_960, 32), PrecisePosition = null };
        check("the sky observer points outward at the south pole and is disabled on flat scenes",
            ManaSky.PlanetEye(south, planet) == new Vector4(0, -1, 0, 1) && ManaSky.PlanetEye(side, Vector4.Zero) == Vector4.Zero, "");

        check("6 am is sunrise, noon a quarter turn on", Near(ManaSky.PhaseAt(6.0), 0.0f) && Near(ManaSky.PhaseAt(12.0), 0.25f), "");
        var constellationSettings = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle };
        check("constellation figures are enabled by default", ManaSky.Evaluate(constellationSettings).ConstellationLines == 1.0f, "");
        constellationSettings.ConstellationLines = false;
        check("constellation figures can still be explicitly disabled", ManaSky.Evaluate(constellationSettings).ConstellationLines == 0.0f, "");
        check("and an hour comes back the hour it was", Near(ManaSky.HoursAt(ManaSky.PhaseAt(17.85)), 17.85f) && Near(ManaSky.HoursAt(ManaSky.PhaseAt(0.0)), 0.0f),
            $"{ManaSky.HoursAt(ManaSky.PhaseAt(17.85))}");

        // The star catalogue's frame: an orthonormal turn, with Polaris held at the observer's latitude all night and
        // facing north (+Z), whatever the hour.
        foreach (var hour in new[] { 0, 5, 11, 17 })
        {
            var (west, up, north) = ManaSky.CelestialFrame(new DateTimeOffset(2026, 12, 20, hour, 0, 0, TimeSpan.Zero));
            var polaris = Vector3.Normalize(new Vector3(0.0f, 0.0f, 1.0f) + new Vector3(0.02f, 0.01f, 0.0f));
            var altitude = MathF.Asin(Vector3.Dot(up, polaris)) * 180.0f / MathF.PI;
            check($"the sky's frame is orthonormal and Polaris sits near 47.6 degrees up at {hour:00}:00 UTC",
                MathF.Abs(west.Length() - 1.0f) < 1e-4f && MathF.Abs(Vector3.Dot(west, up)) < 1e-4f && MathF.Abs(Vector3.Dot(up, north)) < 1e-4f
                    && MathF.Abs(altitude - 47.6f) < 1.5f && Vector3.Dot(north, polaris) > 0.0f ? true : false, $"{altitude:0.0} degrees");
        }

        var newMoon = new DateTimeOffset(2000, 1, 6, 18, 14, 0, TimeSpan.Zero);
        var quarterMoon = newMoon.AddDays(29.530588853 / 4.0);
        var fullMoon = newMoon.AddDays(29.530588853 / 2.0);
        var lastQuarterMoon = newMoon.AddDays(29.530588853 * 0.75);
        check("lunar phase tracks new, quarter, and full moons",
            Near(ManaLunarPhase.PhaseAt(newMoon), 0.0f) && Near(ManaLunarPhase.PhaseAt(quarterMoon), 0.25f) && Near(ManaLunarPhase.PhaseAt(fullMoon), 0.5f),
            $"new {ManaLunarPhase.PhaseAt(newMoon):0.00}, quarter {ManaLunarPhase.PhaseAt(quarterMoon):0.00}, full {ManaLunarPhase.PhaseAt(fullMoon):0.00}");
        check("moon phases have picker emojis and names",
            ManaLunarPhase.EmojiAt(newMoon) == "🌑" && ManaLunarPhase.EmojiAt(quarterMoon) == "🌓" &&
            ManaLunarPhase.EmojiAt(fullMoon) == "🌕" && ManaLunarPhase.NameAt(fullMoon) == "Full moon" &&
            ManaLunarPhase.EmojiAt(lastQuarterMoon) == "🌗" && ManaLunarPhase.NameAt(lastQuarterMoon) == "Last quarter" &&
            ManaLunarPhase.NameAt(newMoon.AddDays(29.530588853 / 8.0)) == "Waxing crescent",
            $"new {ManaLunarPhase.EmojiAt(newMoon)}; crescent {ManaLunarPhase.EmojiAt(newMoon.AddDays(29.530588853 / 8.0))}; full {ManaLunarPhase.EmojiAt(fullMoon)}");
        check("calendar markers appear only on the four principal moon days",
            ManaLunarPhase.PrincipalPhaseEmojiAt(newMoon) == "🌑" &&
            ManaLunarPhase.PrincipalPhaseEmojiAt(quarterMoon) == "🌓" &&
            ManaLunarPhase.PrincipalPhaseEmojiAt(fullMoon) == "🌕" &&
            ManaLunarPhase.PrincipalPhaseEmojiAt(lastQuarterMoon) == "🌗" &&
            ManaLunarPhase.PrincipalPhaseEmojiAt(newMoon.AddDays(29.530588853 / 8.0)) == null,
            "new, first quarter, full, last quarter; none between quarters");
        check("moon illumination ranges from new to quarter to full",
            Near(ManaLunarPhase.Illumination(0.0f), 0.0f) && Near(ManaLunarPhase.Illumination(0.25f), 0.5f) && Near(ManaLunarPhase.Illumination(0.5f), 1.0f),
            $"new {ManaLunarPhase.Illumination(0.0f):0.00}, quarter {ManaLunarPhase.Illumination(0.25f):0.00}, full {ManaLunarPhase.Illumination(0.5f):0.00}");
        var selectedMoonSettings = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, SkyDateTime = fullMoon };
        check("the sky moon follows the selected simulation date",
            Near(ManaSky.Evaluate(selectedMoonSettings).MoonPhase, ManaLunarPhase.PhaseAt(fullMoon)),
            $"{ManaSky.Evaluate(selectedMoonSettings).MoonPhase:0.00}");

        var siderealEpoch = new DateTimeOffset(2000, 1, 1, 6, 0, 0, TimeSpan.Zero);
        check("a sidereal phase completes after 23 h 56 m 4 s",
            Near(ManaSky.SiderealPhaseAt(siderealEpoch), 0.0f) && Near(ManaSky.SiderealPhaseAt(siderealEpoch.AddSeconds(ManaSky.SiderealDaySeconds)), 0.0f),
            $"{ManaSky.SiderealPhaseAt(siderealEpoch.AddSeconds(ManaSky.SiderealDaySeconds)):0.0000}");

        // Ticked at given frame times (the frame clock only moves with frames), so no test waits on the wall clock.
        // Held: a fixed time stays put however many frames go by.
        var held = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, TimeOfDay = 0.4f, TimeSpeed = 0.0f };
        ManaSky.Tick(held, 0.0);
        ManaSky.Tick(held, 0.06);
        check("a held time of day does not move", Near(held.TimeOfDay, 0.4f), $"{held.TimeOfDay}");

        // Running: faster goes further in the same time.
        var slow = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, TimeOfDay = 0.1f, TimeSpeed = 3600.0f };
        var fast = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, TimeOfDay = 0.1f, TimeSpeed = 4.0f * 3600.0f };
        ManaSky.Tick(slow, 0.0);
        ManaSky.Tick(fast, 0.0);
        ManaSky.Tick(slow, 0.08);
        ManaSky.Tick(fast, 0.08);
        var slowGone = slow.TimeOfDay - 0.1f;
        var fastGone = fast.TimeOfDay - 0.1f;
        check("a running day moves on, and 4 hours a second goes further than 1", slowGone > 0.0f && fastGone > slowGone * 2.5f,
            $"1 h/s {slowGone:0.0000}, 4 h/s {fastGone:0.0000}");

        var backwardDate = newMoon.AddDays(2.0);
        var backwards = new ManaIrradianceSettings
        {
            Sky = ManaSkyMode.DayNightCycle,
            SkyDateTime = backwardDate,
            TimeOfDay = 0.001f,
            TimeSpeed = -3600.0f
        };
        ManaSky.Tick(backwards, 0.0);
        ManaSky.Tick(backwards, 0.08);
        check("a negative time speed runs the day backwards across sunrise", backwards.TimeOfDay > 0.95f,
            $"{ManaSky.HoursAt(backwards.TimeOfDay):0.00} h");
        check("negative sky speed moves the simulated date backward", backwards.SkyDateTime < backwardDate,
            backwards.SkyDateTime.ToString("yyyy-MM-dd HH:mm"));

        // An hour a second is a day in 24 seconds: after a (clamped) quarter-second tick, a quarter of an hour.
        var hourly = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, TimeOfDay = 0.0f, TimeSpeed = 3600.0f };
        ManaSky.Tick(hourly, 0.0);
        ManaSky.Tick(hourly, 0.3);
        check("an hour a second moves the clock an hour each second", MathF.Abs(ManaSky.HoursAt(hourly.TimeOfDay) - 6.25f) < 0.02f,
            $"{ManaSky.HoursAt(hourly.TimeOfDay):0.000} h");

        // Only the cycle has a clock: a still day keeps its time.
        var day = new ManaIrradianceSettings { Sky = ManaSkyMode.Day, TimeOfDay = 0.3f, TimeSpeed = 4.0f };
        ManaSky.Tick(day, 0.0);
        ManaSky.Tick(day, 0.03);
        check("a plain day sky has no clock running", Near(day.TimeOfDay, 0.3f), $"{day.TimeOfDay}");

        var real = new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, RealTime = true };
        ManaSky.Tick(real);
        var expected = ManaSky.PhaseAt(DateTime.Now.TimeOfDay.TotalHours);
        check("real time follows the wall clock", MathF.Abs(real.TimeOfDay - expected) < 0.01f || MathF.Abs(real.TimeOfDay - expected) > 0.99f,
            $"{ManaSky.HoursAt(real.TimeOfDay):0.00} h against {ManaSky.HoursAt(expected):0.00} h");

        var summerNoon = new DateTimeOffset(2026, 6, 21, 13, 0, 0, TimeSpan.FromHours(-7));
        var noon = ManaSky.Evaluate(new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, SkyDateTime = summerNoon });
        var midnight = ManaSky.Evaluate(new ManaIrradianceSettings { Sky = ManaSkyMode.DayNightCycle, SkyDateTime = summerNoon.AddHours(12.0) });
        check("noon is full daylight and midnight is dark", noon.Daylight > 0.95f && midnight.Daylight < 0.15f && noon.TowardSun.Y > 0.9f,
            $"noon {noon.Daylight:0.00}, midnight {midnight.Daylight:0.00}");

        var daytimeQuarterMoon = ManaSky.Evaluate(new ManaIrradianceSettings
        {
            Sky = ManaSkyMode.DayNightCycle,
            SkyDateTime = new DateTimeOffset(2023, 7, 25, 15, 0, 0, TimeSpan.FromHours(-7))
        });
        check("a first-quarter moon can be above Seattle in daylight",
            daytimeQuarterMoon.Daylight > 0.9f && daytimeQuarterMoon.TowardMoon.Y > 0.1f,
            $"sun {daytimeQuarterMoon.TowardSun}, moon {daytimeQuarterMoon.TowardMoon}");
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;
}
