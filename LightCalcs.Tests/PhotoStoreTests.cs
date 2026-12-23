#nullable disable
using System;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Rendering;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The saved photorealistic pictures of a project, and the settings they are made with.</summary>
    public class PhotoStoreTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));

        public PhotoStoreTests() => Directory.CreateDirectory(_dir);
        public void Dispose() => Directory.Delete(_dir, true);

        static readonly DateTime Made = new DateTime(2026, 12, 23, 12, 30, 5, DateTimeKind.Utc);

        PhotoRecord Saved(int minute = 0, string room = "Room 203")
        {
            var r = new PhotoRecord { AreaName = "2. korrus / A:osa", RoomName = room, Mode = CalculationMode.Normal, MadeUtc = Made.AddMinutes(minute), CalculatedUtc = Made };
            PhotoStore.Write(_dir, new byte[] { 1, 2, 3 }, ".png", r, "Tavavalgustus");
            return r;
        }

        [Fact]
        public void Write_NamesTheFileAfterWhatItShows_AndNeverOverwrites()
        {
            PhotoRecord a = Saved(), b = Saved();
            Assert.Equal("2. korrus _ A_osa - Room 203 - Tavavalgustus - " + Made.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss") + ".png", Path.GetFileName(a.Path));
            Assert.EndsWith(" (2).png", b.Path);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(a.Path));
            Assert.Throws<DirectoryNotFoundException>(() => PhotoStore.Write(Path.Combine(_dir, "gone"), new byte[1], ".png", new PhotoRecord(), ""));
        }

        [Fact]
        public void Latest_IsNewestFirst_WithoutDeletedFiles()
        {
            PhotoRecord old = Saved(0), gone = Saved(1), last = Saved(2);
            File.Delete(gone.Path);
            Assert.Equal(new[] { last, old }, PhotoStore.Latest(new[] { old, gone, last }));
        }

        [Fact]
        public void ThePhotosAndTheirFolder_AreStoredWithTheProject()
        {
            LightCalcsProject p = ProjectStore.Create("C:\\x\\a.rvt", "a");
            Assert.False(PhotoStore.HasFolder(p));
            p.PhotoFolder = _dir;
            p.Photos.Add(Saved());
            LightCalcsProject back = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            back.Normalise();
            Assert.True(PhotoStore.HasFolder(back));
            Assert.Equal(p.Photos[0].Path, back.Photos.Single().Path);
            Assert.Equal(Made, back.Photos[0].MadeUtc.ToUniversalTime());
            back.PhotoFolder = Path.Combine(_dir, "gone");
            Assert.False(PhotoStore.HasFolder(back));

            LightCalcsProject older = ProjectStore.Deserialize("{\"ProjectKey\":\"x\",\"Photos\":null}");
            older.Normalise();
            Assert.Empty(older.Photos);
            Assert.Equal("", older.PhotoFolder);
        }

        [Fact]
        public void LoadingOtherAreas_KeepsThePhotos()
        {
            LightCalcsProject now = ProjectStore.Create("k", "a"), stored = ProjectStore.Create("k", "a");
            now.PhotoFolder = _dir;
            now.Photos.Add(Saved(1));
            now.Photos.Add(Saved(2));
            stored.PhotoFolder = "elsewhere";
            stored.Photos.Add(new PhotoRecord { Path = now.Photos[0].Path, MadeUtc = now.Photos[0].MadeUtc });
            stored.KeepPhotosOf(now);
            Assert.Equal(_dir, stored.PhotoFolder);
            Assert.Equal(now.Photos.Select(p => p.Path), stored.Photos.Select(p => p.Path));
        }

        [Fact]
        public void APhotoGoesIntoTheReportOnce_AndOutAgain()
        {
            LightCalcsProject p = ProjectStore.Create("k", "a");
            p.ReportOptions.Language = ReportLanguage.Estonian;
            p.ReportOptions.IncludeImages = false;
            PhotoRecord photo = Saved();
            PhotoStore.SetInReport(p, photo, true);
            PhotoStore.SetInReport(p, photo, true);
            ReportImage image = Assert.Single(p.ProjectInfo.Images);
            Assert.Equal(photo.Path, image.Path);
            Assert.Equal("Room 203, 2. korrus / A:osa, tavavalgustuse fotorealistlik pilt, " + Made.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), image.Caption);
            Assert.True(p.ReportOptions.IncludeImages);
            Assert.True(PhotoStore.IsInReport(p, photo));

            p.Photos.Add(photo);
            p.ReportOptions.Language = ReportLanguage.English;
            PhotoStore.TranslateCaptions(p);
            Assert.Contains("photorealistic picture of the normal lighting", image.Caption);
            image.Caption = "Saal õhtul";
            p.ReportOptions.Language = ReportLanguage.Estonian;
            PhotoStore.TranslateCaptions(p);
            Assert.Equal("Saal õhtul", image.Caption);                // the user's own words stay

            PhotoStore.SetCover(p, photo, true);
            Assert.True(PhotoStore.IsCover(p, photo));
            PhotoStore.SetCover(p, Saved(3), false);                  // not the cover: the cover stays
            Assert.True(PhotoStore.IsCover(p, photo));
            PhotoStore.SetCover(p, photo, false);
            Assert.Equal("", p.ProjectInfo.CoverImagePath);

            PhotoStore.SetInReport(p, photo, false);
            Assert.Empty(p.ProjectInfo.Images);
            Assert.True(File.Exists(photo.Path));
        }

        [Fact]
        public void Settings_GiveThePictureItsSize()
        {
            var s = new PhotoSettings();
            Assert.Equal((1920, 1280), s.SizeFor(1.5));
            Assert.Equal((960, 1920), s.SizeFor(0.5));
            Assert.Equal((1920, 200), s.SizeFor(100));
            s.LongSidePx = 3840;
            s.Shape = PhotoShape.Wide16To9;
            Assert.Equal((3840, 2160), s.SizeFor(0.5));
        }

        [Fact]
        public void Settings_ReplaceWhatThisVersionDoesNotKnow()
        {
            PhotoSettings s = PhotoSettings.Usable(new PhotoSettings { LongSidePx = 0, Samples = -1, Shape = (PhotoShape)9, Format = (PhotoFormat)9, Device = (PhotoDevice)9, BrightnessStops = double.NaN });
            Assert.Equal((1920, 256, PhotoShape.AsView, PhotoFormat.Png, PhotoDevice.CardWhenPossible, 0.0), (s.LongSidePx, s.Samples, s.Shape, s.Format, s.Device, s.BrightnessStops));
            Assert.Equal(1920, PhotoSettings.Usable(null).LongSidePx);
            Assert.Equal(3840, PhotoSettings.Usable(new PhotoSettings { LongSidePx = 3840 }).LongSidePx);
        }

        [Fact]
        public void OnlyMemoryRunningOut_LeavesTheCardInUse()
        {
            Assert.True(CyclesRunner.IsOutOfMemory(CyclesRunner.Judge(1, false, "ERROR: System is out of GPU memory").Problem));
            Assert.False(CyclesRunner.IsOutOfMemory(CyclesRunner.Judge(1, false, "Unknown device: CUDA").Problem));
        }
    }
}
