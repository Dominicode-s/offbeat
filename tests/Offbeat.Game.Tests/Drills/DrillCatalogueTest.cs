using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Offbeat.Core.Drills;
using Offbeat.Game.Drills;

namespace Offbeat.Game.Tests.Drills
{
    [TestFixture]
    public class DrillCatalogueTest
    {
        public static IEnumerable<DrillType> Types() => DrillCatalogue.TYPES;

        [TestCaseSource(nameof(Types))]
        public void TestDefaultsAndPresetsAreValid(DrillType type)
        {
            Assert.DoesNotThrow(() => type.Default.Validate());
            Assert.That(DrillCatalogue.TypeOf(type.Default), Is.SameAs(type));

            foreach (var (name, spec) in type.Presets)
            {
                Assert.DoesNotThrow(() => spec.Validate(), name);
                Assert.That(spec.GetType(), Is.EqualTo(type.Default.GetType()), name);
            }
        }

        [TestCaseSource(nameof(Types))]
        public void TestParametersRoundTrip(DrillType type)
        {
            foreach (var parameter in type.Parameters)
            {
                switch (parameter)
                {
                    case NumberParameter n:
                        foreach (double v in new[] { n.Min, n.Max, n.Min + n.Step })
                            Assert.That(n.Get(n.Set(type.Default, v)), Is.EqualTo(v), $"{n.Label} = {v}");
                        Assert.That(n.Get(type.Default), Is.InRange(n.Min, n.Max), $"{n.Label}'s default is reachable");
                        break;

                    case OptionParameter o:
                        foreach (var (value, label) in o.Options)
                            Assert.That(o.Get(o.Set(type.Default, value)), Is.EqualTo(value), $"{o.Label} = {label}");
                        Assert.That(o.Options.Select(x => x.Value), Does.Contain(o.Get(type.Default)));
                        break;
                }
            }
        }

        [Test]
        public void TestEveryDrillTypeIsInTheLibrary()
        {
            var specTypes = typeof(DrillSpec).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(DrillSpec)) && !t.IsAbstract);
            Assert.That(DrillCatalogue.TYPES.Select(t => t.Default.GetType()), Is.EquivalentTo(specTypes));
        }

        [Test]
        public void TestSpeedTestModeSwitch()
        {
            var type = DrillCatalogue.TypeOf(new SpeedTestDrill());
            var mode = (OptionParameter)type.Parameters[0];
            var length = (NumberParameter)type.Parameters[1];

            var counted = mode.Set(type.Default, 1);
            Assert.That(counted, Is.EqualTo(new SpeedTestDrill { Taps = 100 }));
            Assert.That(length.Get(length.Set(counted, 250)), Is.EqualTo(250));
            Assert.That(((SpeedTestDrill)length.Set(counted, 250)).Taps, Is.EqualTo(250));
            Assert.That(mode.Set(counted, 0), Is.EqualTo(new SpeedTestDrill { Seconds = 10 }));
        }

        [Test]
        public void TestBurstSizeKeepsVariationValid()
        {
            var type = DrillCatalogue.TypeOf(new BurstDrill());
            var size = (NumberParameter)type.Parameters[1];
            var spec = new BurstDrill { BurstSize = 15, SizeVariation = 13 };

            Assert.DoesNotThrow(() => size.Set(spec, 3).Validate(), "variation clamped with the size");
        }

        [Test]
        public void TestUnknownTypeIsRefused()
        {
            Assert.Throws<ArgumentNullException>(() => DrillCatalogue.TypeOf(null!));
        }
    }
}
