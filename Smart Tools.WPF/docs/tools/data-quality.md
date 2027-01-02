# Data Quality: how each tool works

Check, de-duplicate and compare. Code: `Tools/DataQuality/`. The numbers below come from the code; change them here when the code changes.

- [Find Similar Files](#find-similar-files)
- [Duplicate Data](#duplicate-data)
- [Validate Data](#validate-data)
- [File Differences](#file-differences)
- [Text Difference](#text-difference)
- [Hash & Checksum Verifier](#hash--checksum-verifier)

---

## Find Similar Files

Finds files with the **same content even when the files differ**: another format, size or quality, and flipped, rotated, cropped, edited or trimmed copies. Pictures are only compared with pictures, videos with videos, audio with audio, documents with documents. "All types" runs them one after the other.

Code: `FindSimilar/`. Engines: OpenCV (pictures, video), FFmpeg (decoding), and our own in `FindSimilar/Core/` for sound, documents and time lines. Everything runs on this PC; there is no database to install.

### The scan, step by step

1. **List the files.** The kind is decided by the extension. Empty files, files under the chosen minimum size, linked folders and (optionally) system files are skipped. With several chosen folders, a file they reach by two paths (a mapped drive and its share, a chosen folder that links to another) is listed once (`SameFile.OnePathEach`). Folders that cannot be opened are counted and reported.
2. **Make a signature per file**: a small description of what the file looks or sounds like.
3. **Match** signatures into pairs.
4. **Group** the pairs.
5. **Choose the file to keep** in each group and tick the others.

Signatures are saved in `similar_cache.bin`, keyed by path, size and date, so a new scan only reads what changed. Each one is also written to a journal as it is made, so a stopped or crashed scan keeps its work. A file whose decoder hangs is skipped after a time limit. Signatures of deleted files are dropped when a scan saves; those on a drive that is not connected are kept.

### Scanning while you work in the list

A scan started with results in the list leaves that list alone: ticking, comparing, moving and deleting go on as usual (`_isScanning` only locks the options). When it finishes, its results wait in a bar above the list (`HoldResults`, `similar_results_new.json`, so they survive closing the app) until "Show new results" is pressed.

- Showing them first runs `ScanSession.Check`: files deleted, moved or changed since the scan are left out, and a group that lost its kept file is unticked.
- A newer scan takes the place of results still waiting. One that found nothing does not.
- With an empty list, results are shown at once.

### Files from earlier scans

With "Also compare with files from earlier scans" on (off by default), the scan also compares with files outside the chosen folders whose signature is in `similar_cache.bin` (`SimilarManager.Earlier.cs`):

- Only files that are still there, with the same size and date, and whose signature can be used as it is. With Fast off, videos only known from a fast scan are left out.
- They are not read again, except a video that only had a quick look and shares something with a chosen one.
- They come after the chosen files in the list (from index `own` on), and no matcher compares two of them with each other. Every group has at least one file from the chosen folders.
- They carry the tag "Earlier scan" (a clock icon in the list) and are never ticked by a rule (`SimilarFileItem.Matches`). Deleting or moving ones you ticked yourself says how many are outside the folders.
- **One file reached by two paths** (a mapped drive and its share, a linked folder) is not a copy of itself: files with the same size and date are checked by volume and file number, and left out when they are the same or Windows can't tell.
- Short clips of an earlier video are only found by sound. Songs at another speed are only looked for from the chosen side.

### Pictures

Every picture is reduced to grey, at most 512 px on its long side, so size and format stop mattering. Two things are computed:

- **A perceptual hash** (64 bits describing light and dark areas), for the picture in 4 rotations, each also mirrored: 8 hashes.
- **Feature points** (ORB, up to 300 corners and edges), for the picture and its mirror. A smooth picture with under 200 is searched again for fainter ones.

Matching:

- **Hash pass.** Two pictures match when few enough bits differ. At threshold 85 that is up to 9 of 64. Flipped or rotated matches must be closer (75 % of that), and nearly blank pictures closer still (50 %).
- **Crop and edit pass** (option "find cropped copies"). Pictures sharing at least 15 feature prefixes are shortlisted, then verified: the points must agree on one plain shift and scale (RANSAC homography) with at least half the matches agreeing. The result is shown as 55 + the number of agreeing points, capped at 98, so an edited copy is never called identical. At threshold 85 it therefore takes about 30 agreeing points.

### Videos

A video becomes a row of frame descriptions: up to 240 frames, eight per second for videos under 6 seconds, one per second up to 4 minutes, then wider steps. Below about half a second there are too few frames to match.

**Which videos are read whole** (`SimilarManager.VideoReads.cs`).

- **Fast** (default), videos over 90 seconds: at most 32 stored frames, jumping to each.
- **Fast**, up to 90 seconds: read whole. Only when decoding is the expensive part (more pixels than 90 s of 1080p, so longer 4K) a quick look comes first: the frames that are stored whole, at most two a second. Such a video is then read whole when it shares at least two pictures and a third of the different ones (within 8 of 64 bits) with another, or when it stores fewer than one different frame per 4 seconds.
- **What Fast can miss:** among those heavy videos, a copy that was cut or saved again.
- **Fast off:** every video up to 15 minutes is read whole. Nothing is left out, but thousands of long or 4K videos can take days.

**No sound here.** 3.12.1 also compared the sound in the quick look. To do so it read the sound of every video it already knew: 22 hours for 33,952 known videos on a hard disk, where 3.12.0 needed 8 seconds. Never read a file again that has a usable signature.

**Hard disks.** The disk is the limit, and several programs reading at once make it jump: four ffmpegs got 15 MB/s out of a disk that gives 110 to 165. So `ReadAheadAsync` reads files up to 128 MB from start to end, one at a time, and up to eight ffmpegs decode them from memory. Measured on a real library: 0.55 s per video instead of 1.8 s.

The quick look is kept in the cache as the file's part `keys`; the part `sound` is only made by the clip search.

Each frame has its black bars removed and is hashed whole, mirrored, in several crop windows (slight crops, and 16:9 cut to 9:16, 1:1 or 4:3) and in four quarters.

0. **Who to compare.** `SimilarVideoIndex` (on `Core/FrameHashIndex.cs`) looks up every frame among those of all the other videos. Only pairs with a frame in common go on, so thousands of videos do not mean millions of comparisons. Videos with exactly the same frames are compared once, for all of them.
1. **Slide.** Those pairs are tested by sliding one video along the other until the most frames agree. A frame agrees when at most 8 of 64 bits differ (at threshold 85), or when 3 of its 4 quarters agree. Blank frames never count. A pair is dropped as soon as it can no longer reach the threshold. `similarity = share of the shorter video's frames that found a partner - half the average bit difference`
2. **Second look** (`SimilarManager.Video.cs`), for pairs the slide did not settle. The frames that do look alike are points (time in one, time in the other). `Core/LineFit.cs` looks for straight lines through them: a line gives the offset **and the speed**, several lines mean the scenes were put in another order. That is only a hint, so 8 moments of both videos are then read at 480 px and compared by hash and by feature points. A moment that disagrees counts for half; the result is capped at 97. A hint needs frames of at least two different scenes. The answers are kept in `similar_looks.txt` (`LookStore.cs`, up to 500,000, also "nothing in common"), under a hash of both files and the placement, so the next scan only looks at new or changed pairs. With some files ffmpeg hangs when one run opens them several times: after 30 seconds their moments are read one by one (`LookAsync`). Raise `LookStore.Revision` when this step judges differently.

Copies at another speed get the tag "Other speed or pitch" and are never ticked. Frames seconds apart make a line lean on their own, so the tag needs a lean bigger than the frames can be off, or one that fits the two lengths (`LineFit.IsOtherSpeed`). Otherwise the pair counts as trimmed and is ticked like any copy, except the longer file while the shorter one is kept (`SimilarTag.LooseTiming`): it says "Longer than the one kept, so not ticked".

#### Short clips inside long files (videos: option, off by default; songs: always)

When one file is at least twice as long as the other (clip of 10 s or more). Code: `SimilarManager.Clips.cs`, `SimilarManager.Video.cs`, rules in `ClipSearch.cs`.

1. By sound, with the audio engine below. At least 60 % of the clip must be found.
2. Videos not matched by sound: the stored frames of the long video, with their real times, against the clip at 4 frames a second. The places the line fit suggests are confirmed as in the second look; at least 55 % of the moments must agree.
3. Each long file with clips becomes its own group. The long file is kept; no keep rule or auto-select ticks anything there. The compare view opens at the clip's position.

With the option on, the normal matching leaves such unequal pairs to this pass.

### Audio

FFmpeg decodes the whole file to 8 kHz mono. `AudioSketch` keeps the strongest peaks of its spectrum (time and pitch). `AudioMatcher` puts pairs of nearby peaks in an index in memory; files are candidates when at least 3 % of the pairs asked agree on one time shift (chance gives less, real copies gave 9 % or more), and the peaks themselves decide: a second is the same when a third of its peaks are in the other file at that moment. This survives re-encoding, noise, another volume and cuts.

Files with no partner are tried again at other speeds (about half to double), with and without the change of pitch: first with 200 pairs, and with 800 only where those already point somewhere. Those matches show at most 95 %, carry the tag "Other speed or pitch" and are never ticked. Silent files and very short ones are left out.

### Documents

Text, Word, PowerPoint, OpenDocument, PDF and spreadsheets (not the old .doc / .xls / .ppt). Code: `Core/DocumentSketch.cs`, `SheetTable.cs`, `DocumentMatcher.cs`.

- **Same content first.** The text is read out of the file and evened out (spacing, line breaks). Only the same content in the same format is ticked.
- **Text:** runs of 3 words, hashed; MinHash finds the likely pairs, then the shared runs give the similarity. Numbers are compared too, so two invoices from one template are told apart. Under 8 words only the exact check is used.
- **Spreadsheets:** the header is set apart, rows are compared in any order, then cells, so a table with more rows or a few changed cells is a version, and another table with the same header is not.
- Another version or format is shown but never ticked. Scans without text, protected and damaged files are left out.

### Measuring a change

`tools/similar-bench` makes a folder of altered copies and lookalikes and scores a scan of it (`keep` = a second scan with what the last one saved): `similar-bench make <folder> [audio|video|image|library] [seed=N]`, then `similar-bench run <folder> [audio|video|image|library] [fast] [strict]`. `library` = 1080p videos of which most have no copy, for the reading time. `strict` = every video gets the quick look first, however small. Set `SIMILAR_BENCH_APP` to another build's folder (ending in `\`) to score that build. An engine is only replaced when the new one scores better.

### Progress and time left

Each step counts from 0 to 100 on its own: reading, reading in full, comparing, looking closer, clips. "About ... left" is for the step that is running, from the speed of the last five minutes (`SimilarEta.cs`). It shows after 40 seconds, and nothing at all when it would be over 10 days.

### The threshold

The slider (70 to 100, default 85) and the "% alike" shown are the same scale. Nothing below the threshold is shown. Lower it to catch heavier edits: a trimmed video in fast mode can score about 80.

### Groups

Every file in a group matches **the kept file** directly. A matching B and B matching C does not put C next to A. When two copies match the keeper but not each other, this is remembered: if you choose a new keeper, a copy that does not match it is left unticked.

Tags explain each copy: flipped, rotated, cropped or edited, trimmed or different length (over 10 % difference), different size, different format.

### Which file is kept (Auto-select)

| Rule | Keeps |
|---|---|
| Best resolution (default) | Most pixels, then longest, then largest file |
| Longest | Longest (to the second), then most pixels, then largest |
| Largest / Smallest file | By size |
| Oldest / Newest | By modified date |

Ties go to the shortest path. A rule can be set for all kinds, or separately for Videos, Images, Audio and Documents. "Pick best" in a group uses the same rule.

### Reviewing and comparing

The group panel lists the files with their resolution, size and length. The side-by-side view plays two files. For videos it **starts both at the moment they share** (a clip at 0:00 beside the full recording at 0:12):

- Both are read again at up to 8 frames a second (fewer for long videos) and slid along each other.
- The start is the first place where 3 frames in a row agree.
- If the pictures give nothing, the soundtracks are tried.
- Results are saved in `similar_moments.json` (no paths, only a hash of path, size and date).

The view is one card per file (name, picture, its own time line and sound, facts, and on the copy "Remove" and "Keep this one instead"), a player bar for what moves both, and the group's actions in the header. While everything is silent, a side's sound button turns on that side alone.

With "Find matching moments ahead of time" on, this is done in the background after a scan, kept file against each copy. While you compare, only the pair on screen is worked on.

### Deleting and moving

- Deletes go to the Recycle Bin unless you turn that off.
- **Just before each file is removed**, the tool checks that a file staying behind is still there with the same size and date. If not, the file is left alone and listed with the reason.
- Selecting every file of a group asks first.
- A move never overwrites (adds "(2)"). Across drives the file is copied, its SHA-256 checked, and only then is the original removed.
- "Delete checked" removes the ticked files of the group on screen.

### Continue later

Results are saved in `similar_results.json` (this one does hold file paths). Like the signatures and the other saved answers it is encrypted with the Windows account, except in a portable copy. On the next start you can Continue or Discard. Deleted or changed files are left out, a group that lost its kept file is unticked, and nothing is checked while a drive is missing.

---

## Duplicate Data

Finds files that are **the same**, mainly byte for byte. Code: `DuplicateFinder/`.

### Match modes

SHA-256 (default), CRC32, MD5, SHA-1, byte-by-byte, or "Same content, any format".

### The funnel (reads as little as possible)

1. **Size.** A file with a unique size has no duplicate, so it is never opened.
2. **Quick fingerprint.** A hash of the first and last 16 KB. Files of 32 KB or less are fully compared here.
3. **Full comparison.** Hash of the whole file, or a direct byte comparison.
4. **Verify** (on by default). Files with the same hash are compared byte for byte before they are trusted.

Options: subfolders, minimum size, hidden and system files, file type (images, videos, audio, documents), extensions to include or skip. Overlapping folders are not counted twice and linked folders are not followed. With several chosen folders, a file they reach by two paths is listed once, so its only copy can never be taken for a duplicate (`SameFile.OnePathEach`: same size and date, then volume and file number).

### Same content, any format

Runs after the exact pass, on one copy of each exact group plus everything that matched nothing.

| Level | Also matches | Pictures | Videos | Audio: overlap / length difference |
|---|---|---|---|---|
| Format only | Another file type or codec | Hash, 96 % | Frame hash, 96 % | 92 % / 2 % |
| Small | Resized, recompressed, colour changes | Hash, 92 % | Frame hash, 92 % | 80 % / 5 % |
| Medium | Flipped, rotated, letterboxed, trimmed, intro or outro | Two hashes in 8 orientations | Frames vote for a time offset; 85 % found, length at least 60 % | 60 % / 15 % |
| Heavy | Cropped, negative colours | Also centre crops and feature points (first 800 pictures) | Also crops; 80 % found, length at least 30 % | 60 % / 15 % |

Songs are compared on their first 60 seconds, at most 6,000 songs per scan. Videos and songs need FFmpeg; without it they are only compared byte for byte, and the tool says so.

**Same-content groups are not ticked automatically**, because the files really differ. Check them, then choose a keep rule.

### Which copy is kept

Oldest (default), newest, shortest path, the copy in the first folder listed, or highest quality (most pixels, then largest file).

Deleting, moving, the "kept copy still there" check and Continue work as in Find Similar Files.

---

## Validate Data

Checks whether files are **broken**. Code: `ValidateFiles/`. It only reads files, unless you use quarantine.

### Results

| Status | Meaning |
|---|---|
| Valid | The chosen checks passed |
| Warning | Works but something is off (wrong extension, encrypted, silent, very small) |
| Corrupted | Damaged |
| Unknown | Could not be checked (in use, access denied, no codec). Says nothing about the file |
| Skipped / Cancelled | Left out on purpose, or the scan was stopped |

### Checks for every file

It exists, is not empty, can be read, and its first bytes match its extension. A real file under the wrong extension is a warning ("rename it"), not damage.

### By type

| Type | Checks (\* = on by default) |
|---|---|
| Pictures | \*Full decode of every pixel, \*end marker present (JPEG, PNG, GIF: a cut JPEG still opens, with a grey area), damaged photo information, unusually small (under 50 px) |
| Video | \*Container header, \*picture and \*sound decode, length against the track, frame check: Quick (start and end), Standard (six samples) or Full |
| Audio | \*Header, \*full decode, \*cut-off WAV (size declared in the file), length, silence (nothing above −80 dB) |
| PDF | \*`%%EOF` marker, \*cross-reference table, \*encryption |
| Office and OpenDocument | \*Required parts present, \*every part read (checks its CRC), embedded pictures and fonts, password |
| ZIP, GZ, TAR | \*Every entry extracted in memory and CRC-checked, \*password, zip bomb (expands 100× and over 500 MB) |
| 7z, RAR and other archives | Header only |

Old `.doc`, `.xls` and `.ppt` files are checked by header only.

### After the scan

**Quarantine** moves only damaged or warning files to a folder, never overwriting, and writes `quarantine log.csv` (original path and new path) so they can be put back. **Report** saves a CSV. Cancelling keeps what was already checked.

---

## File Differences

Compares two files line by line. Code: `FileDifferences/`.

- **Text** is read by its byte-order mark, else as UTF-8, else Latin-1. Minified `.json` is laid out first.
- **Word, Excel, PowerPoint, OpenDocument and PDF** are compared by the text inside. Formatting and pictures are not compared.
- **Binary files and files over 64 MB** are compared only as identical or different.
- The line comparison is the Myers algorithm (the one Git uses). Removed and added lines are paired side by side and the changed words and letters are highlighted. Highlighting is skipped for lines over 2,000 characters or with less than 25 % in common.
- "Ignore case" and "ignore spaces" are optional. Hidden unchanged lines keep 3 lines around each change.
- Notes tell you when only line endings, encoding or the final line break differ.

`similarity = 2 × unchanged lines ÷ all lines of both files`

---

## Text Difference

The same comparison engine as File Differences, on text you paste or type. You can load a text file of up to 8 MB into either side; binary files are refused. The result can be copied or saved as a unified diff (the format `git diff` prints).

---

## Hash & Checksum Verifier

Computes and checks file hashes. Code: `HashVerifier/`.

**Algorithms:** MD5, SHA-1, SHA-256, SHA-384, SHA-512, CRC32. Several at once still read each file only once.

| Mode | What it does |
|---|---|
| Compute | Shows the hashes |
| Expected | Compares with a hash you paste. The algorithm is detected from its length; spaces, colons, dashes and `0x` are ignored |
| Checksum list | Reads `SHA256SUMS`, `.sha256`, `.md5`, `.sfv` and similar (GNU, BSD and SFV line styles, or a lone hash) |

In list mode, files are matched by full path, then by a unique name. Verdicts: **Match**, **Mismatch**, **Missing** (listed, not found), **Extra** (not in the list), **Unreadable**, **Cancelled**. Results can be saved as a checksum file.
