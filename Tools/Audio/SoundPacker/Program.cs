using System.Diagnostics;
using System.Text.Json;
using ManaCore.Audio;

// Packs WAVs as QOA: SoundPacker <jobs.json>, a map of each WAV to the file to write. publish_assets.py runs it.
// A sound that would come out rougher than this is written as it was, decibels of signal over noise.
const double Rough = 12;
if (args.Length != 1)
{
    Console.Error.WriteLine("SoundPacker <jobs.json>");
    return 1;
}
var jobs = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(args[0]))!;
var clock = Stopwatch.StartNew();
long before = 0;
long after = 0;
Parallel.ForEach(jobs, job =>
{
    var wav = File.ReadAllBytes(job.Key);
    var clip = ManaAudioClip.FromWav(wav);
    var packed = ManaQoa.Encode(clip);
    if (Clarity(clip, ManaQoa.Decode(packed)) < Rough)
    {
        Console.WriteLine($"Left as it was, too rough packed: {job.Key}");
        packed = wav;
    }
    File.WriteAllBytes(job.Value, packed);
    Interlocked.Add(ref before, wav.Length);
    Interlocked.Add(ref after, packed.Length);
});
Console.WriteLine($"Sounds: {jobs.Count} packed, {before / 1048576.0:0.0} to {after / 1048576.0:0.0} MiB in {clock.Elapsed.TotalSeconds:0.0} s.");
return 0;

static double Clarity(ManaAudioClip original, ManaAudioClip packed)
{
    double signal = 0;
    double noise = 0;
    for (var i = 0; i < original.Samples.Length; i++)
    {
        double sample = original.Samples.Span[i];
        var error = sample - packed.Samples.Span[i];
        signal += sample * sample;
        noise += error * error;
    }
    if (noise == 0)
    {
        return double.PositiveInfinity;
    }
    return 10 * Math.Log10(signal / noise);
}
