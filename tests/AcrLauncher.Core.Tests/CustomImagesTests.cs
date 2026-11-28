using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class CustomImagesTests
{
    [Fact]
    public void Store_copies_and_replaces_per_key_and_remove_stays_in_its_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "acrl-pics-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "store");
        try
        {
            Directory.CreateDirectory(root);
            var a = Path.Combine(root, "a.png"); File.WriteAllBytes(a, [1]);
            var b = Path.Combine(root, "b.JPG"); File.WriteAllBytes(b, [2]);
            var key = CustomImages.LiveryKey("Car_Mod@Cars/Mod", "Livery:01");

            var first = CustomImages.Store(dir, a, key);
            var second = CustomImages.Store(dir, b, key);            // picking again replaces the old copy
            Assert.Equal(".jpg", Path.GetExtension(second));
            Assert.False(File.Exists(first));
            Assert.Single(Directory.GetFiles(dir));
            Assert.True(File.Exists(a));                             // the original is left alone
            Assert.DoesNotContain(':', Path.GetFileName(second));
            Assert.NotEqual(second, CustomImages.Store(dir, a, CustomImages.CarKey("Car_Mod@Cars/Mod")));

            Assert.Throws<InvalidDataException>(() => CustomImages.Store(dir, Path.Combine(root, "x.txt"), key));

            CustomImages.Remove(dir, a);                             // outside the folder: never deleted
            Assert.True(File.Exists(a));
            CustomImages.Remove(dir, second);
            Assert.False(File.Exists(second));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
