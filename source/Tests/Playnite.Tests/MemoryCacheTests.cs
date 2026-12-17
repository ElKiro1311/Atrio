using NUnit.Framework;
using Playnite.Common;

namespace Playnite.Tests
{
    [TestFixture]
    public class MemoryCacheTests
    {
        [Test]
        public void TheSamePictureTwiceTakesUpRoomOnceTest()
        {
            var cache = new MemoryCache(100);
            for (var i = 0; i < 50; i++)
            {
                Assert.AreEqual(i == 0, cache.TryAdd("cover", "picture", 10));
            }

            Assert.IsTrue(cache.TryAdd("other", "picture", 10));
            Assert.IsTrue(cache.TryGet("cover", out _));
            Assert.IsTrue(cache.TryGet("other", out _));
        }

        [Test]
        public void WhatIsOverTheLimitLeavesTest()
        {
            var cache = new MemoryCache(100);
            for (var i = 0; i < 30; i++)
            {
                cache.TryAdd(i.ToString(), "picture", 10);
                System.Threading.Thread.Sleep(1);
            }

            var left = 0;
            for (var i = 0; i < 30; i++)
            {
                left += cache.TryGet(i.ToString(), out _) ? 1 : 0;
            }

            Assert.AreEqual(10, left);
        }
    }
}
