using System.Net;
using System.Text;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class PresentationTests
{
    // addresses as the sites made them on 2026-12-16
    const string GoogleDragged = "https://www.google.com/maps/dir/43.979,7.409/La+Boll%C3%A8ne-V%C3%A9subie,+06450/43.9777,7.3886/@43.9834093,7.2892633,12z/data=!4m15!4m14!1m0!1m10!1m1!1s0x12cdbb6be458ebcf:0x1547509e2d3e22a1!2m2!1d7.332509!2d43.990704!3m4!1m2!1d7.3638517!2d43.9344206!3s0x12cdbc1d5f85d0a9:0x486f6b19b91b9646!1m0!3e0?entry=ttu";
    const string MapyRoute = "https://mapy.com/zakladni?planovani-trasy&rs=coor&ri=&rs=coor&ri=&rc=9RD7FwvJNzdOQfal&mrp=%7B%22c%22%3A111%7D";

    static void Near(GeoPoint? p, double lat, double lon)
    {
        Assert.NotNull(p);
        Assert.Equal(lat, p.Value.Lat, 4);
        Assert.Equal(lon, p.Value.Lon, 4);
    }

    [Fact]
    public void GoogleRouteWithADraggedPoint()
    {
        var r = MapLinks.Read(GoogleDragged);
        Assert.Equal("Google Maps", r.Source);
        Assert.Equal(4, r.Stops.Count);
        Near(r.Stops[0].At, 43.979, 7.409);
        Near(r.Stops[1].At, 43.990704, 7.332509);
        Assert.Equal("La Bollène-Vésubie, 06450", r.Stops[1].Name);
        Near(r.Stops[2].At, 43.9344206, 7.3638517);
        Near(r.Stops[3].At, 43.9777, 7.3886);
    }

    [Fact]
    public void MapyRouteAndDocumentedLink()
    {
        var r = MapLinks.Read(MapyRoute);
        Assert.Equal(2, r.Stops.Count);
        Near(r.Stops[0].At, 43.9790, 7.4090);
        Near(r.Stops[1].At, 43.9777, 7.3886);
        var d = MapLinks.Read("https://mapy.com/fnc/v1/route?start=7.4090,43.9790&end=7.3886,43.9777&routeType=car_fast&waypoints=7.4,43.98");
        Assert.Equal(3, d.Stops.Count);
        Near(d.Stops[1].At, 43.98, 7.4);
    }

    [Theory]
    [InlineData("https://www.google.com/maps/dir/?api=1&origin=43.1,7.1&destination=43.2,7.2&waypoints=43.15,7.15|43.16,7.16", 4)]
    [InlineData("https://maps.google.com/?saddr=43.1,7.1&daddr=43.15,7.15+to:43.2,7.2", 3)]
    [InlineData("https://maps.apple.com/?saddr=43.1,7.1&daddr=43.2,7.2&dirflg=d", 2)]
    [InlineData("https://maps.apple.com/directions?source=43.1,7.1&waypoint=43.15,7.15&destination=43.2,7.2&mode=driving", 3)]
    [InlineData("https://www.openstreetmap.org/directions?engine=fossgis_osrm_car&route=43.1%2C7.1%3B43.2%2C7.2#map=12/43.1/7.1", 2)]
    [InlineData("https://www.bing.com/maps?rtp=pos.43.1_7.1~pos.43.2_7.2", 2)]
    [InlineData("https://graphhopper.com/maps/?point=43.1,7.1&point=43.2,7.2", 2)]
    [InlineData("https://brouter.de/brouter-web/#map=12/43.1/7.1/standard&lonlats=7.1,43.1;7.2,43.2&profile=car", 2)]
    [InlineData("43.1, 7.1\n43.2, 7.2", 2)]
    [InlineData("43.1° N, 7.1° E; 43.2° N, 7.2° E", 2)]
    public void OtherSites(string link, int stops)
    {
        var r = MapLinks.Read(link);
        Assert.Equal(stops, r.Stops.Count);
        Near(r.Stops[0].At, 43.1, 7.1);
        Near(r.Stops[^1].At, 43.2, 7.2);
    }

    [Fact]
    public void PlacesByNameAreLeftToLookUp()
    {
        var r = MapLinks.Read("La Bollène-Vésubie → Peïra-Cava");
        Assert.All(r.Stops, s => Assert.Null(s.At));
        Assert.Equal("Peïra-Cava", r.Stops[1].Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Turini")]
    [InlineData("https://www.google.com/maps/@43.9,7.4,12z")]
    [InlineData("https://www.rally-maps.com/Rallye-Monte-Carlo-2020")]
    public void UnusableInputsSaySo(string text) => Assert.Throws<MapLinkException>(() => MapLinks.Read(text));

    [Fact]
    public void LinkKinds()
    {
        Assert.True(MapLinks.IsShort("https://maps.app.goo.gl/abc"));
        Assert.True(MapLinks.IsShort("https://mapy.com/s/kucalajuca"));
        Assert.False(MapLinks.IsShort(GoogleDragged));
        Assert.Equal("https://www.google.com/maps/d/kml?forcekml=1&mid=1AbC", MapLinks.MyMapsKml("https://www.google.com/maps/d/u/0/viewer?mid=1AbC&ll=43,7"));
        Assert.Equal("Rallye Monte Carlo 2020", MapLinks.RallyMapsName("https://www.rally-maps.com/Rallye-Monte-Carlo-2020"));
        Assert.Equal("https://maps.app.goo.gl/abc", MapLinks.Clean("maps.app.goo.gl/abc"));
    }

    [Fact]
    public void Files()
    {
        static MapRoad Of(string s, string ext) => MapLinks.ReadFile(Encoding.UTF8.GetBytes(s), ext);
        var gpx = Of("""<gpx xmlns="http://www.topografix.com/GPX/1/1"><trk><name>SS1</name><trkseg><trkpt lat="43.1" lon="7.1"><ele>5</ele></trkpt><trkpt lat="43.2" lon="7.2"/></trkseg></trk></gpx>""", ".gpx");
        Assert.Equal("SS1", gpx.Lines.Single().Name);
        Near(gpx.Lines[0].Points[0], 43.1, 7.1);
        var kml = Of("""<kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><name>A</name><LineString><coordinates>7.1,43.1,0 7.2,43.2,0</coordinates></LineString></Placemark><Placemark><name>P</name><Point><coordinates>7,43</coordinates></Point></Placemark></Document></kml>""", ".kml");
        Near(kml.Lines.Single().Points[1], 43.2, 7.2);
        var json = Of("""{"type":"FeatureCollection","features":[{"type":"Feature","properties":{"name":"B"},"geometry":{"type":"LineString","coordinates":[[7.1,43.1],[7.2,43.2]]}}]}""", ".geojson");
        Assert.Equal("B", json.Lines.Single().Name);
        Assert.Equal(2, Of("lat,lon\n43.1,7.1\n43.2,7.2\n", ".csv").Lines[0].Points.Count);
        Assert.Throws<MapLinkException>(() => Of("not a file", ".gpx"));
        Assert.Throws<MapLinkException>(() => Of("""<!DOCTYPE x [<!ENTITY e "a">]><gpx/>""", ".gpx"));
    }

    [Fact]
    public void PolylineThereAndBack()
    {
        var line = new List<GeoPoint> { new(43.979, 7.409), new(43.9777, 7.3886), new(-12.5, -70.25) };
        Assert.Equal(line, MapServices.Decode(MapServices.Encode(line)));
    }

    static PresentationProject Straight()
    {
        // 1 km east, climbing 100 m
        var road = StageRoadLine.FromGeo([new(44, 7), new(44, 7 + 1000 / (111195.08 * Math.Cos(44 * Math.PI / 180)))]);
        road.SetHeights(Enumerable.Range(0, road.Count).Select(i => 500 + 100.0 * i / (road.Count - 1)).ToArray());
        road.Surfaces = [new() { Name = "Tarmac", Share = 1 }];
        return new PresentationProject
        {
            Name = "Test", RoadSource = "Mapy", Roads = [road], From = "A", To = "B", Region = "R", Country = "France",
            Variants = [new() { Name = "A", StageName = "A - B" }, new() { Name = "B", StageName = "B - A", Reverse = true }, new() { Name = "Short", FromKm = 0.25, ToKm = 0.75 }],
        };
    }

    [Fact]
    public void VariantsAreMeasured()
    {
        var p = Straight();
        var f = p.Route(p.Variants[0])!;
        Assert.Equal(1.0, f.LengthKm, 1);
        Assert.InRange(f.Z[0], 500, 505);
        Assert.Equal(3, f.SectorsKm.Count);
        Assert.Equal(f.LengthKm, f.SectorsKm.Sum(), 6);
        Near(f.Start, 44, 7);
        var r = p.Route(p.Variants[1])!;
        Assert.Equal(0, r.S[0]);
        Assert.True(r.Z[0] > r.Z[^1] && r.X[0] > r.X[^1]);
        Assert.Equal(0.5, p.Route(p.Variants[2])!.LengthKm, 3);
        Assert.Null(p.Route(new StageVariant { FromKm = 5 }));
    }

    [Fact]
    public void TextsHoldTheFactsOnly()
    {
        var p = Straight();
        p.Landscape = ["Forest"];
        for (var i = 0; i < 12; i++)
        {
            var text = p.Draft(i);
            Assert.Contains("Test", text);
            Assert.Contains("asphalt", text);
            Assert.Contains("ense forests", text);
            Assert.InRange(text.Length, 100, PresentationProject.MaxDescription);
        }
        Assert.NotEqual(p.Draft(0), p.Draft(1));
        var sheet = p.DataSheet();
        Assert.Contains("| `StartLocation` Latitude / Longitude | 15840000 / 2520000", sheet);
        Assert.Contains("| `WeatherConfig` | (to choose) |", sheet);
        Assert.Contains("OpenStreetMap contributors", sheet);
        Assert.Equal("", new PresentationProject().Draft());
    }

    [Fact]
    public void ProfileAndMarksStayInThePicture()
    {
        var p = Straight();
        var line = StageDrawing.Profile(p.Route(p.Variants[0])!);
        Assert.InRange(line.Count, 2, 6);
        Assert.Equal(112, line[0].Y, 0);
        Assert.Equal(47, line[^1].Y, 0);
        var (k, x, y) = StageDrawing.Frame(p.Roads);
        var px = Enumerable.Range(0, p.Roads[0].Count).Select(i => (p.Roads[0].At(i).X * k + x, p.Roads[0].At(i).Y * k + y)).ToList();
        Assert.Equal(16, px[0].Item1, 3);
        Assert.Equal(784, px[^1].Item1, 3);
        var m = StageDrawing.MarksOf(px, px, px[5]);
        Assert.Equal(0, m.ArrowAngle, 6);
        Assert.InRange(m.Flag.X, 22, 778);
    }

    [Fact]
    public void ProjectsAreKept()
    {
        var root = Directory.CreateTempSubdirectory("pres").FullName;
        try
        {
            var a = PresentationProject.Create(root, "Turini: night", false);
            var b = PresentationProject.Create(root, "Turini: night", false);
            Assert.NotEqual(a.Dir, b.Dir);
            a.Roads = Straight().Roads;
            a.Description = "é";
            a.Save();
            var back = PresentationProject.All(root).Single(p => p.Dir == a.Dir);
            Assert.Equal(a.Roads[0].Xyz, back.Roads[0].Xyz);
            Assert.Equal("é", back.Description);
            Assert.Equal("Turini: night", back.Name);
        }
        finally { Directory.Delete(root, true); }
    }

    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { lock (Asked) Asked.Add(r.RequestUri!.AbsoluteUri); return Task.FromResult(answer(r)); }
    }

    [Fact]
    public async Task ARoadIsFilledEvenWhenSomeServicesFail()
    {
        var shape = MapServices.Encode([new(44, 7), new(44.01, 7.02)]).Replace("\\", "\\\\");
        var fake = new Fake(r => r.RequestUri!.AbsolutePath switch
        {
            "/route" => new(HttpStatusCode.OK) { Content = new StringContent("""{"trip":{"legs":[{"shape":"SHAPE"}]}}""".Replace("SHAPE", shape)) },
            "/trace_attributes" => new(HttpStatusCode.OK) { Content = new StringContent("""{"edges":[{"length":1.5,"surface":"gravel","names":["D 1"],"road_class":"tertiary"},{"length":0.5,"surface":"paved"}]}""") },
            "/reverse" => new(HttpStatusCode.OK) { Content = new StringContent("""{"address":{"village":"Moulinet","state":"PACA","country":"France"}}""") },
            _ => new(HttpStatusCode.NotFound),
        });
        var maps = new MapServices(["routing = http://r", "places = http://p", "heights = http://h"], fake, TimeSpan.Zero);
        var p = new PresentationProject { Name = "X" };
        var notes = await RoadFinder.FillAsync(p, maps, MapLinks.Read("44,7\n44.01,7.02"), 0, _ => { }, default);
        Assert.Single(notes); // the heights
        Assert.False(p.Roads[0].HasHeights);
        Assert.Equal(["Gravel", "Tarmac"], p.Roads[0].Surfaces.Select(s => s.Name));
        Assert.Equal(0.75, p.Roads[0].Surfaces[0].Share);
        Assert.Equal("Moulinet", p.From);
        Assert.Equal(["X - Forward", "X - Reverse"], p.Variants.Select(v => v.StageName));
        Assert.All(fake.Asked, a => Assert.DoesNotContain("X", a));
    }

    [Fact]
    public async Task AShortLinkIsFollowedToTheRouteOnly()
    {
        var fake = new Fake(r =>
        {
            var m = new HttpResponseMessage(HttpStatusCode.Found);
            m.Headers.Location = new Uri(GoogleDragged);
            return m;
        });
        var road = await RoadFinder.OpenAsync(new MapServices(null, fake, TimeSpan.Zero), "maps.app.goo.gl/abc", default);
        Assert.Equal(4, road.Stops.Count);
        Assert.Single(fake.Asked); // Google's page itself is never loaded
    }
    [Fact]
    public void The_arrow_stays_on_the_map_when_the_start_is_at_its_edge()
    {
        List<(double X, double Y)> road = [(90, 14), (110, 30), (115, 400), (300, 780)];
        var m = StageDrawing.MarksOf(road, road, (110, 14));
        Assert.InRange(m.Arrow.X, 20, StageDrawing.MapSize - 20);
        Assert.InRange(m.Arrow.Y, 20, StageDrawing.MapSize - 20);
    }

    [Fact]
    public void The_arrow_follows_the_road_and_not_its_first_bend()
    {
        // 100 m to the west, then 4 km to the east
        var road = Enumerable.Range(0, 11).Select(i => (X: 400.0 - i, Y: 100.0)).Concat(Enumerable.Range(1, 400).Select(i => (X: 390.0 + i, Y: 104.0))).ToList();
        var s = road.Select((_, i) => i * 10.0).ToList();
        var a = StageDrawing.Ahead(road, s);
        Assert.True(a.X > 405, $"aims at {a.X}");
    }

    [Theory]
    [InlineData(true, 2.0, false, 2.0, 0.0)]    // pinned start
    [InlineData(false, 5.0, false, 0.0, 5.0)]   // pinned finish
    [InlineData(false, 0.01, true, 0.0, 0.0)]   // a finish at the road's beginning: all of it, the other way
    [InlineData(true, 10.0, true, 0.0, 0.0)]    // a start at its end: the same
    public void One_end_is_set(bool start, double km, bool reverse, double from, double to)
    {
        var v = new StageVariant();
        v.SetEnd(start, km, 10);
        Assert.Equal((reverse, from, to), (v.Reverse, v.FromKm, v.ToKm));
    }

    [Fact]
    public void Ends_are_as_driven()
    {
        var v = new StageVariant();
        v.SetEnd(true, 8, 10);
        v.SetEnd(false, 3, 10); // further back than the start
        Assert.Equal((true, 3.0, 8.0), (v.Reverse, v.FromKm, v.ToKm));
        Assert.Equal((8.0, 3.0), v.Ends());
        v.SetEnd(false, null, 10); // no finish: to the end of the road on that side
        Assert.Equal((true, 0.0, 8.0), (v.Reverse, v.FromKm, v.ToKm));
        v.SetEnd(false, 9, 10);
        Assert.Equal((false, 8.0, 9.0), (v.Reverse, v.FromKm, v.ToKm));
    }

    [Fact]
    public void A_click_beside_the_road_finds_the_place_on_it()
    {
        var p = Straight();
        var f = StageDrawing.Frame(p.Roads);
        var n = StageDrawing.Nearest(p.Roads[0], f, 400, 300);
        Assert.InRange(n.Km, 0.45, 0.55);
        Assert.InRange(n.X, 399, 401);
        Assert.Equal(0, StageDrawing.Nearest(p.Roads[0], f, -50, 400).Km, 2);
    }

    [Fact]
    public void The_photo_mod_gets_the_stage_s_list_and_keeps_the_player_s_keys()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var from = Path.Combine(root, "bundled");
            Directory.CreateDirectory(Path.Combine(from, "Scripts"));
            File.WriteAllText(Path.Combine(from, "Scripts", "main.lua"), "-- new");
            File.WriteAllText(Path.Combine(from, "config.txt"), "default");
            var g = new GameInstall(Path.Combine(root, "game"), "1");
            var mod = Path.Combine(g.Ue4ssModsDir, PresentationKit.PhotoMod);
            Directory.CreateDirectory(mod);
            File.WriteAllText(Path.Combine(mod, "config.txt"), "mine");
            var p = PresentationProject.Create(root, "Col de Turini", false);
            PresentationKit.InstallPhotoMod(g, p, from);
            Assert.Equal("mine", File.ReadAllText(Path.Combine(mod, "config.txt")));
            Assert.Equal(p.ShotsFile(), File.ReadAllText(Path.Combine(mod, "shots.txt")));
            Assert.Equal("-- new", File.ReadAllText(Path.Combine(mod, "Scripts", "main.lua")));
        }
        finally { Directory.Delete(root, true); }
    }

    static PresentationProject Place(string name, string country, double lat, string surface, params string[] land)
    {
        var p = new PresentationProject { Name = name, Country = country, Latitude = lat, Longitude = 10, Surface = surface };
        p.Landscape.AddRange(land);
        return p;
    }

    [Fact]
    public void A_plate_fits_its_place()
    {
        List<string> Of(PresentationProject p, bool picture = false) => PlateRules.DesignsFor(PlateRules.FactsOf(p), picture);
        var crete = Of(Place("Crete", "Greece", 35.2, "Gravel", "Mountains", "Coast"));
        Assert.Contains("greek", crete);
        Assert.DoesNotContain("lights", crete);
        Assert.Equal("lights", Of(Place("Lapland", "Finland", 67, "Snow", "Forest"))[0]);
        var flat = Of(Place("Masuria", "Poland", 53.8, "Gravel", "Lakes"));
        Assert.Equal("lake", flat[0]);
        foreach (var no in new[] { "greek", "peaks", "hairpins", "waves", "contours", "picture" }) Assert.DoesNotContain(no, flat);
        Assert.Equal("picture", Of(Place("Masuria", "Poland", 53.8, "Gravel", "Lakes"), true)[0]);
        // nothing known yet: still some to choose from
        Assert.True(Of(new PresentationProject { Name = "x" }).Count >= 4);
        var f = PlateRules.FactsOf(new PresentationProject { Name = "x" });
        Assert.Equal((300, 300), (f.Heights.Length, f.Bends.Length));
        Assert.All(f.Heights.Concat(f.Bends), v => Assert.InRange(v, 0, 1));
    }

    [Fact]
    public void Plate_colours_are_the_places_and_always_real_colours()
    {
        Assert.NotEqual(PlateRules.ColoursFor("France", "")[0], PlateRules.ColoursFor("France", "Corsica")[0]);
        foreach (var (country, region) in new[] { ("France", "Corsica"), ("Norway", ""), ("", ""), ("Nowhere", "x") })
        {
            var all = PlateRules.ColoursFor(country, region);
            Assert.True(all.Count >= 3);
            Assert.All(all, c => Assert.True(PlateColours.IsColour(c.Main) && PlateColours.IsColour(c.Second) && PlateColours.IsColour(c.Accent)));
        }
        Assert.False(PlateColours.IsColour("#12345G"));
        Assert.False(PlateColours.IsColour("red"));
    }

    [Fact]
    public void The_plates_settings_are_kept_in_the_project()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var p = PresentationProject.Create(root, "Plate", false);
            Assert.Null(PresentationProject.Load(p.Dir)!.Plate);
            p.Plate = new PlateSettings { Design = "sun", Name = "Atlas", Colours = new("#010203", "#040506", "#070809") };
            p.Save();
            var s = PresentationProject.Load(p.Dir)!.Plate!;
            Assert.Equal(("sun", "Atlas", null, new PlateColours("#010203", "#040506", "#070809")), (s.Design, s.Name, s.Top, s.Colours));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Every_plate_design_has_a_name_in_every_language()
    {
        foreach (var (code, _) in L.Languages.Where(l => l.Code != "en"))
        {
            L.Set(code);
            foreach (var (_, name) in PlateRules.Designs) Assert.True(L.T(name) != name, $"{code}: {name}");
        }
        L.Set("en");
    }

    [Fact]
    public void The_newest_shot_of_a_name_is_taken_and_not_one_of_a_longer_name()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            void Put(string n, int minutes) { var f = Path.Combine(dir, n); File.WriteAllText(f, ""); File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, 1).AddMinutes(minutes)); }
            Put("T_A.png", 1); Put("T_A_1.png", 2); Put("T_A_Full.png", 3); Put("T_AB.png", 4);
            Assert.Equal("T_A_1.png", Path.GetFileName(PresentationKit.NewestShot(dir, "T_A")));
            Assert.Null(PresentationKit.NewestShot(dir, "T_C"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
