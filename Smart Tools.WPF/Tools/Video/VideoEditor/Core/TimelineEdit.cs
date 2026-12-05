using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Every change to a video project. Each returns a NEW project (the old one stays for undo) and never throws on a
    /// bad id or time: it returns the project unchanged. The video track closes up by itself (ripple): trimming or
    /// deleting a clip moves the clips after it. Titles and sounds stay where they are.
    /// </summary>
    public static class TimelineEdit
    {
        /// <summary>Most clips, titles or sounds in one project.</summary>
        public const int MaxItems = 1000;

        public static string NewId() => Guid.NewGuid().ToString("N")[..12];

        private static int Count(VideoProject p) => p.Video.Count + p.Titles.Count + p.Audio.Count;

        // =================================================================
        //  Adding
        // =================================================================

        /// <summary>Adds a whole video file to the video track at <paramref name="index"/> (end when out of range).</summary>
        public static VideoProject AddVideo(VideoProject p, MediaFileInfo media, int index, out string id)
        {
            id = "";
            if (!media.HasVideo || media.Seconds < TimelineMath.MinLength || Count(p) >= MaxItems) return p;
            id = NewId();
            var clip = new TimelineVideoClip(id, media.Path, 0, media.Seconds, media.Seconds, media.HasAudio);
            var list = p.Video.ToList();
            list.Insert(Math.Clamp(index, 0, list.Count), clip);
            return p with { Video = list };
        }

        /// <summary>
        /// Adds a sound file (or the sound of a video) to audio track <paramref name="track"/> at <paramref name="start"/>;
        /// if something is already there it goes to the first free place after it.
        /// </summary>
        public static VideoProject AddAudio(VideoProject p, MediaFileInfo media, int track, double start, out string id)
        {
            id = "";
            if (!media.HasAudio || media.Seconds < TimelineMath.MinLength || Count(p) >= MaxItems) return p;
            track = Math.Clamp(track, 0, 1);
            id = NewId();
            var clip = new TimelineAudio(id, media.Path, track, 0, 0, media.Seconds, media.Seconds);
            double at = FreeStart(p.Audio.Where(a => a.Track == track), Math.Max(0, start), clip.Length);
            return p with { Audio = p.Audio.Append(clip with { Start = at }).OrderBy(a => a.Start).ToList() };
        }

        public static VideoProject AddTitle(VideoProject p, string text, double start, double length, out string id)
        {
            id = "";
            if (Count(p) >= MaxItems) return p;
            id = NewId();
            var title = new TimelineTitle(id, text, Math.Max(0, start), Math.Max(TimelineMath.MinLength, length));
            return p with { Titles = p.Titles.Append(title).OrderBy(t => t.Start).ToList() };
        }

        /// <summary>The first start at or after <paramref name="wanted"/> where <paramref name="length"/> seconds fit between the others.</summary>
        private static double FreeStart(IEnumerable<TimelineAudio> others, double wanted, double length)
        {
            double at = wanted;
            foreach (var o in others.OrderBy(o => o.Start))
            {
                if (o.End <= at + 1e-9) continue;
                if (o.Start >= at + length - 1e-9) break;
                at = o.End;
            }
            return at;
        }

        // =================================================================
        //  Split
        // =================================================================

        /// <summary>
        /// Splits the item <paramref name="id"/> at timeline time <paramref name="time"/> into two. Nothing happens when
        /// the time is not inside it or a part would be shorter than <see cref="TimelineMath.MinLength"/>.
        /// </summary>
        public static VideoProject Split(VideoProject p, string id, double time, out string newId)
        {
            newId = "";
            if (Count(p) >= MaxItems) return p;

            int vi = IndexOf(p.Video, id);
            if (vi >= 0)
            {
                var c = p.Video[vi];
                double at = time - TimelineMath.VideoStarts(p.Video)[vi];
                if (at < TimelineMath.MinLength || c.Length - at < TimelineMath.MinLength) return p;
                newId = NewId();
                var list = p.Video.ToList();
                list[vi] = c with { Out = c.In + at };
                list.Insert(vi + 1, c with { Id = newId, In = c.In + at, Into = null });
                return p with { Video = list };
            }

            int ti = IndexOf(p.Titles, id);
            if (ti >= 0)
            {
                var t = p.Titles[ti];
                double at = time - t.Start;
                if (at < TimelineMath.MinLength || t.Length - at < TimelineMath.MinLength) return p;
                newId = NewId();
                var list = p.Titles.ToList();
                list[ti] = t with { Length = at };
                list.Insert(ti + 1, t with { Id = newId, Start = time, Length = t.Length - at });
                return p with { Titles = list };
            }

            int ai = IndexOf(p.Audio, id);
            if (ai >= 0)
            {
                var a = p.Audio[ai];
                double at = time - a.Start;
                if (at < TimelineMath.MinLength || a.Length - at < TimelineMath.MinLength) return p;
                newId = NewId();
                var list = p.Audio.ToList();
                list[ai] = a with { Out = a.In + at, FadeOut = 0 };
                list.Insert(ai + 1, a with { Id = newId, Start = time, In = a.In + at, FadeIn = 0 });
                return p with { Audio = list };
            }
            return p;
        }

        /// <summary>Splits everything under the playhead on the given items (or the video clip under it when none is given).</summary>
        public static VideoProject SplitAt(VideoProject p, double time, IReadOnlyCollection<string> ids, out List<string> newIds)
        {
            newIds = new List<string>();
            var targets = ids.ToList();
            if (targets.Count == 0 && TimelineMath.VideoIndexAt(p.Video, time) is int i and >= 0) targets.Add(p.Video[i].Id);
            foreach (string id in targets)
            {
                p = Split(p, id, time, out string made);
                if (made.Length > 0) newIds.Add(made);
            }
            return p;
        }

        // =================================================================
        //  Trim (edges)
        // =================================================================

        /// <summary>Sets where a video clip starts and ends in its file (ripple: later clips move). Clamped to the file.</summary>
        public static VideoProject TrimVideo(VideoProject p, string id, double newIn, double newOut)
        {
            int i = IndexOf(p.Video, id);
            if (i < 0) return p;
            var c = p.Video[i];
            newIn = Math.Clamp(newIn, 0, c.SourceSeconds - TimelineMath.MinLength);
            newOut = Math.Clamp(newOut, newIn + TimelineMath.MinLength, c.SourceSeconds);
            return Replace(p, c with { In = Math.Round(newIn, 3), Out = Math.Round(newOut, 3) });
        }

        /// <summary>Moves a title's edges (seconds on the timeline).</summary>
        public static VideoProject TrimTitle(VideoProject p, string id, double start, double end)
        {
            int i = IndexOf(p.Titles, id);
            if (i < 0) return p;
            start = Math.Max(0, start);
            end = Math.Max(start + TimelineMath.MinLength, end);
            return Replace(p, p.Titles[i] with { Start = Math.Round(start, 3), Length = Math.Round(end - start, 3) });
        }

        /// <summary>
        /// Moves a sound's edges on the timeline: the start edge also moves where it starts in its file. Clamped to
        /// the file and to its neighbours on the same track.
        /// </summary>
        public static VideoProject TrimAudio(VideoProject p, string id, double start, double end)
        {
            int i = IndexOf(p.Audio, id);
            if (i < 0) return p;
            var a = p.Audio[i];
            var (lo, hi) = Room(p.Audio, a);
            // Start edge: file position follows (In = old In + shift), never before the file's beginning.
            double earliest = Math.Max(lo, a.Start - a.In);
            start = Math.Clamp(start, earliest, a.End - TimelineMath.MinLength);
            double newIn = a.In + (start - a.Start);
            double latest = Math.Min(hi, start + (a.SourceSeconds - newIn));
            end = Math.Clamp(end, start + TimelineMath.MinLength, latest);
            return Replace(p, a with { Start = Math.Round(start, 3), In = Math.Round(newIn, 3), Out = Math.Round(newIn + (end - start), 3) });
        }

        /// <summary>The free span around a sound on its track (from the previous one's end to the next one's start).</summary>
        private static (double Lo, double Hi) Room(IReadOnlyList<TimelineAudio> audio, TimelineAudio a)
        {
            double lo = 0, hi = double.MaxValue;
            foreach (var o in audio)
            {
                if (o.Id == a.Id || o.Track != a.Track) continue;
                if (o.End <= a.Start + 1e-9) lo = Math.Max(lo, o.End);
                else if (o.Start >= a.End - 1e-9) hi = Math.Min(hi, o.Start);
            }
            return (lo, hi);
        }

        // =================================================================
        //  Move
        // =================================================================

        /// <summary>Puts the video clips <paramref name="ids"/> (kept in their order) before the clip now at <paramref name="index"/>.</summary>
        public static VideoProject MoveVideo(VideoProject p, IReadOnlyCollection<string> ids, int index)
        {
            var moving = p.Video.Where(v => ids.Contains(v.Id)).ToList();
            if (moving.Count == 0) return p;
            int before = p.Video.Take(Math.Clamp(index, 0, p.Video.Count)).Count(v => ids.Contains(v.Id));
            var rest = p.Video.Where(v => !ids.Contains(v.Id)).ToList();
            rest.InsertRange(Math.Clamp(index - before, 0, rest.Count), moving);
            if (rest.Select(v => v.Id).SequenceEqual(p.Video.Select(v => v.Id))) return p;
            return p with { Video = rest };
        }

        public static VideoProject MoveTitle(VideoProject p, string id, double start)
        {
            int i = IndexOf(p.Titles, id);
            if (i < 0) return p;
            var list = p.Titles.ToList();
            list[i] = list[i] with { Start = Math.Round(Math.Max(0, start), 3) };
            return p with { Titles = list.OrderBy(t => t.Start).ToList() };
        }

        /// <summary>
        /// Moves a sound to <paramref name="track"/> at <paramref name="start"/>. If it would overlap another sound
        /// there, it stops against it (the nearest free place on the side it came from), else it stays.
        /// </summary>
        public static VideoProject MoveAudio(VideoProject p, string id, int track, double start)
        {
            int i = IndexOf(p.Audio, id);
            if (i < 0) return p;
            var a = p.Audio[i];
            track = Math.Clamp(track, 0, 1);
            start = Math.Max(0, start);
            var others = p.Audio.Where(o => o.Id != id && o.Track == track).OrderBy(o => o.Start).ToList();
            double? best = null;
            foreach (double candidate in new[] { start }.Concat(others.Select(o => o.End)).Concat(others.Select(o => o.Start - a.Length)))
            {
                if (candidate < 0) continue;
                if (others.Any(o => candidate < o.End - 1e-9 && candidate + a.Length > o.Start + 1e-9)) continue;
                if (best == null || Math.Abs(candidate - start) < Math.Abs(best.Value - start)) best = candidate;
            }
            if (best == null) return p;
            var list = p.Audio.ToList();
            list[i] = a with { Track = track, Start = Math.Round(best.Value, 3) };
            return p with { Audio = list.OrderBy(o => o.Start).ToList() };
        }

        // =================================================================
        //  Delete, properties
        // =================================================================

        /// <summary>Removes the items (video clips close up the gap).</summary>
        public static VideoProject Delete(VideoProject p, IReadOnlyCollection<string> ids)
        {
            if (ids.Count == 0) return p;
            var video = p.Video.Where(v => !ids.Contains(v.Id)).ToList();
            if (video.Count > 0 && video[0].Into != null) video[0] = video[0] with { Into = null };
            return p with
            {
                Video = video,
                Titles = p.Titles.Where(t => !ids.Contains(t.Id)).ToList(),
                Audio = p.Audio.Where(a => !ids.Contains(a.Id)).ToList(),
            };
        }

        /// <summary>Sets how clip <paramref name="id"/> blends in from the one before it (the first clip has none).</summary>
        public static VideoProject SetTransition(VideoProject p, string id, TransitionKind kind, double seconds)
        {
            int i = IndexOf(p.Video, id);
            if (i <= 0) return p;
            var into = kind == TransitionKind.None || seconds <= 0 ? null : new ClipTransition(kind, Math.Round(Math.Clamp(seconds, 0.1, TimelineMath.MaxTransition), 2));
            return Replace(p, p.Video[i] with { Into = into });
        }

        /// <summary>Puts a changed item back in place of the one with the same id (any track).</summary>
        public static VideoProject Replace(VideoProject p, object item)
        {
            switch (item)
            {
                case TimelineVideoClip v when IndexOf(p.Video, v.Id) is int i and >= 0:
                    var vl = p.Video.ToList(); vl[i] = Sane(v); return p with { Video = vl };
                case TimelineTitle t when IndexOf(p.Titles, t.Id) is int j and >= 0:
                    var tl = p.Titles.ToList(); tl[j] = Sane(t); return p with { Titles = tl.OrderBy(x => x.Start).ToList() };
                case TimelineAudio a when IndexOf(p.Audio, a.Id) is int k and >= 0:
                    var al = p.Audio.ToList(); al[k] = Sane(a); return p with { Audio = al.OrderBy(x => x.Start).ToList() };
                default:
                    return p;
            }
        }

        private static TimelineVideoClip Sane(TimelineVideoClip v) => v with { Volume = Math.Clamp(v.Volume, 0, 4) };

        private static TimelineTitle Sane(TimelineTitle t) => t with
        {
            Start = Math.Max(0, t.Start),
            Length = Math.Max(TimelineMath.MinLength, t.Length),
            Size = Math.Clamp(t.Size, 0.02, 0.4),
            Fade = Math.Clamp(t.Fade, 0, t.Length / 2),
            Text = t.Text.Length > 2000 ? t.Text[..2000] : t.Text,
        };

        private static TimelineAudio Sane(TimelineAudio a) => a with
        {
            Volume = Math.Clamp(a.Volume, 0, 4),
            FadeIn = Math.Clamp(a.FadeIn, 0, a.Length),
            FadeOut = Math.Clamp(a.FadeOut, 0, a.Length - Math.Clamp(a.FadeIn, 0, a.Length)),
        };

        /// <summary>Finds any item by id (video clip, title or sound), or null.</summary>
        public static object? Find(VideoProject p, string id) =>
            (object?)p.Video.FirstOrDefault(v => v.Id == id) ?? (object?)p.Titles.FirstOrDefault(t => t.Id == id) ?? p.Audio.FirstOrDefault(a => a.Id == id);

        private static int IndexOf(IReadOnlyList<TimelineVideoClip> list, string id) { for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return i; return -1; }
        private static int IndexOf(IReadOnlyList<TimelineTitle> list, string id) { for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return i; return -1; }
        private static int IndexOf(IReadOnlyList<TimelineAudio> list, string id) { for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return i; return -1; }
    }

    /// <summary>Undo / redo of whole projects (they are immutable, so a step is just the project before it).</summary>
    public sealed class ProjectHistory
    {
        private const int Limit = 200;
        private readonly List<VideoProject> _undo = new();
        private readonly List<VideoProject> _redo = new();

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>Call before replacing <paramref name="before"/> with a changed project.</summary>
        public void Push(VideoProject before)
        {
            _undo.Add(before);
            if (_undo.Count > Limit) _undo.RemoveAt(0);
            _redo.Clear();
        }

        public VideoProject? Undo(VideoProject current)
        {
            if (_undo.Count == 0) return null;
            var p = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(current);
            return p;
        }

        public VideoProject? Redo(VideoProject current)
        {
            if (_redo.Count == 0) return null;
            var p = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(current);
            return p;
        }

        public void Clear()
        {
            _undo.Clear();
            _redo.Clear();
        }
    }
}
