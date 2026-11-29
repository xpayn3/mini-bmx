using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The shop: every bike on the studio turntable (Logs/shop_<id>.png), a purchase + its reveal (shop_reveal.png).
    /// The wallet / owned flags are put back afterwards (they're the player's PlayerPrefs).
    public sealed class ShopTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

        static IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, name), tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        [UnityTest]
        public IEnumerator ShopShowsAndSells()
        {
            int money = ShopWallet.Money;
            int fuzzOwned = PlayerPrefs.GetInt("runout.owned.fuzz", 0);
            SceneManager.LoadScene("Shop");
            for (int i = 0; i < 20; i++) yield return null;
            var shop = Object.FindFirstObjectByType<Shop>();
            Assert.IsNotNull(shop, "the Shop scene has the shop");
            Assert.GreaterOrEqual(shop.bikes.Count, 4, "every bike model is for sale");
            var show = typeof(Shop).GetMethod("Show", NP);
            for (int i = 0; i < shop.bikes.Count; i++)
            {
                show.Invoke(shop, new object[] { i });
                yield return new WaitForSecondsRealtime(2.5f);
                var bike = GameObject.Find("Bike");
                Assert.IsNotNull(bike, shop.bikes[i].id + " is on the turntable");
                yield return Shot("shop_" + shop.bikes[i].id + ".png");
            }
            // close on the RUNOUT DH: tyre wall + rim lettering, the down tube logo
            show.Invoke(shop, new object[] { 2 });
            typeof(Shop).GetField("_distT", NP).SetValue(shop, 2.4f);
            yield return new WaitForSecondsRealtime(3f);
            int decals = Object.FindObjectsByType<UnityEngine.Rendering.HighDefinition.DecalProjector>(FindObjectsSortMode.None).Length;
            Assert.GreaterOrEqual(decals, 6, "tyre / rim lettering both sides of both wheels + the down tube logo");
            yield return Shot("shop_logos.png");
            typeof(Shop).GetField("_distT", NP).SetValue(shop, 2.7f);
            PlayerPrefs.DeleteKey("runout.owned.fuzz");
            ShopWallet.Money = 15000;
            show.Invoke(shop, new object[] { 1 });   // NEXO FIZZ, $3,100
            yield return null;
            typeof(Shop).GetMethod("Buy", NP).Invoke(shop, null);
            Assert.IsTrue(ShopWallet.Owns("fuzz"), "bought");
            Assert.AreEqual(15000 - 3100, ShopWallet.Money, "paid");
            yield return new WaitForSecondsRealtime(3.3f);
            yield return Shot("shop_reveal.png");
            yield return new WaitForSecondsRealtime(3.5f);
            ShopWallet.Money = money;
            PlayerPrefs.SetInt("runout.owned.fuzz", fuzzOwned);
            Debug.Log("WORLDTEST shop ok: " + shop.bikes.Count + " bikes");
        }
    }
}
