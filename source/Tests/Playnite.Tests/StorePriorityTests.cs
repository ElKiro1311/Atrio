using Newtonsoft.Json;
using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Playnite.Tests
{
    [TestFixture]
    public class StorePriorityTests
    {
        [Test]
        public void TheSavedOrderComesBackAsItWasTest()
        {
            var order = AtrioSettings.GetDefaultStorePriority().AsEnumerable().Reverse().ToList();
            var json = JsonConvert.SerializeObject(new AtrioSettings { StorePriority = order });
            CollectionAssert.AreEqual(order, JsonConvert.DeserializeObject<AtrioSettings>(json).StorePriority);
        }

        [Test]
        public void ARepeatedOrderKeepsTheLastOneTest()
        {
            var factory = AtrioSettings.GetDefaultStorePriority();
            var chosen = factory.AsEnumerable().Reverse().ToList();
            CollectionAssert.AreEqual(chosen, AtrioSettings.LastOrder(factory.Concat(factory).Concat(chosen)));
            CollectionAssert.AreEqual(factory, AtrioSettings.LastOrder(new List<Guid>(factory)));
        }
    }
}
