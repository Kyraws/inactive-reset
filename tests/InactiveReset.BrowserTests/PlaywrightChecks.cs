using System.Text.Json;
using System.Text.Json.Nodes;
using InactiveReset.Core;
using InactiveReset.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

internal static class PlaywrightChecks
{
    public static async Task RunAsync(string endpoint, Func<string, Func<Task<string>>, Task> run)
    {
        using var playwright = await Playwright.CreateAsync();
        // Attach to the real isolated WebView2 control; no separate Chromium installation.
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync(endpoint, new() { Timeout = 15000 });
        var page = browser.Contexts.Single().Pages.Single();
        page.SetDefaultTimeout(10000);

        async Task Check(string name, Func<UiTestHost, Task<string>> check, int expectedWrites = 0)
        {
            await using var host = new UiTestHost();
            host.SeedLibrary();
            var errors = new List<string>();
            void PageError(object? sender, string error) => errors.Add(error);
            page.PageError += PageError;
            try
            {
                await run("playwright-" + name, async () =>
                {
                    await page.GotoAsync(host.Server.Url);
                    await Expect(page.Locator("#connection")).ToContainTextAsync("main menu");
                    var detail = await check(host);
                    if (host.Menu.Writes != expectedWrites)
                        throw new Exception($"Expected {expectedWrites} menu writes, got {host.Menu.Writes}.");
                    if (errors.Count != 0) throw new Exception("Unhandled page errors: " + string.Join("; ", errors));
                    return detail + $"; {host.AttachmentReads} polling attachment attempts refused by the fixture";
                });
            }
            finally
            {
                page.PageError -= PageError;
                await page.GotoAsync("about:blank"); // Stop polling before disposing the fake backend.
            }
        }

        await Check("library-search", async host =>
        {
            await page.GetByRole(AriaRole.Navigation, new() { Name = "Workspace" })
                .GetByRole(AriaRole.Button, new() { Name = "Checkpoint Library" }).ClickAsync();
            await Expect(page.Locator("#checkpointCards .checkpoint-item")).ToHaveCountAsync(1);
            var sort = page.GetByRole(AriaRole.Combobox, new() { Name = "Sort checkpoints" });
            await sort.PressAsync("Space");
            await Expect(page.Locator("#librarySort:open")).ToHaveCountAsync(1);
            if (await sort.EvaluateAsync<string>("el => getComputedStyle(el, '::picker(select)').backgroundColor") != "rgb(33, 27, 25)")
                throw new Exception("The open dropdown does not use the workspace panel palette.");
            await page.Keyboard.PressAsync("End");
            await page.Keyboard.PressAsync("Enter");
            await Expect(sort).ToHaveValueAsync("track");
            await Expect(sort).ToBeFocusedAsync();
            await page.Locator("#librarySearch").FillAsync("does-not-exist");
            await Expect(page.Locator("#checkpointCards .checkpoint-item")).ToHaveCountAsync(0);
            await Expect(page.Locator("#checkpointCards")).ToContainTextAsync("No matching named checkpoints");
            await page.Locator("#librarySearch").FillAsync("VALID");
            await Expect(page.Locator("#checkpointCards .checkpoint-item")).ToHaveCountAsync(1);
            await Expect(page.Locator("#libraryPreview")).ToContainTextAsync("Valid checkpoint");
            return "Keyboard dropdown and focus, themed picker, search recovery and checkpoint preview";
        });

        await Check("barcelona-layouts", async host =>
        {
            const string track = "Circuit de Barcelona";
            const string catalogUrl = "**/api/session/catalog", mapsUrl = "**/api/track-maps";
            const string stateUrl = "**/api/state", geometryUrl = "**/api/track-map?id=barcelona-current";
            CaptureService.Save(new Checkpoint
            {
                Name = "Barcelona checkpoint", TrackName = track, VehicleName = "Test car",
                Pose = new(new(1, 2, 3), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)),
            }, Path.Combine(host.DataDirectory, "checkpoints"));
            static object Barcelona(string id, string version) => new
            {
                id, sceneDesc = "BARCELONAELMS", name = "4 Hours of Barcelona", shortName = $"Circuit de Barcelona {version}"
            };
            await page.RouteAsync(catalogUrl, async route =>
            {
                var response = await route.FetchAsync();
                var payload = JsonNode.Parse(await response.TextAsync())!;
                payload["tracks"] = JsonSerializer.SerializeToNode(new[]
                {
                    Barcelona("barcelona-current", "1.07"),
                    new { id = "barcelona-national", sceneDesc = "BARCELONANATIONAL", name = "Barcelona National", shortName = "Barcelona National" },
                    new { id = "monza", sceneDesc = "MONZA", name = "Monza", shortName = "Monza" }
                });
                await route.FulfillAsync(new() { Response = response, Json = payload });
            });
            await page.RouteAsync(mapsUrl, route => route.FulfillAsync(new() { Json = new { tracks = new[] { Barcelona("barcelona-old", "1.05") } } }));
            await page.RouteAsync(stateUrl, async route =>
            {
                var response = await route.FetchAsync();
                var payload = JsonNode.Parse(await response.TextAsync())!;
                payload["session"] = JsonSerializer.SerializeToNode(new { track, vehicle = "Test car" });
                await route.FulfillAsync(new() { Response = response, Json = payload });
            });
            await page.RouteAsync(geometryUrl, route => route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = """{"id":"barcelona-current","points":[{"type":0,"x":0,"z":0},{"type":0,"x":100,"z":0},{"type":0,"x":100,"z":100}]}"""
            }));
            try
            {
                await page.ReloadAsync();
                await page.Locator(".workspace-nav [data-page=practice]").ClickAsync();
                await Expect(page.Locator("#practiceMap .map-road")).ToHaveAttributeAsync("points", new System.Text.RegularExpressions.Regex(@"\d+,\d+ \d+,\d+ \d+,\d+"));
                await page.Locator(".workspace-nav [data-page=library]").ClickAsync();
                await page.Locator("#libraryCircuits button").Filter(new() { HasText = "Barcelona" }).ClickAsync();
                var picker = page.Locator("#mapLayout");
                await Expect(picker).ToHaveValueAsync("barcelona-current");
                await Expect(picker.Locator("option[value=barcelona-national]")).ToHaveCountAsync(1);
                await Expect(picker.Locator("option:not([value=''])")).ToHaveCountAsync(2);
                await Expect(page.Locator("#checkpointCards")).ToContainTextAsync("Barcelona checkpoint");
                return "Practice renders the installed Barcelona map and the Library offers only Barcelona layouts";
            }
            finally
            {
                foreach (var url in new[] { catalogUrl, mapsUrl, stateUrl, geometryUrl }) await page.UnrouteAsync(url);
            }
        });

        await Check("library-scroll", async host =>
        {
            var directory = Path.Combine(host.DataDirectory, "checkpoints");
            for (var i = 1; i <= 32; i++)
                CaptureService.Save(new Checkpoint
                {
                    Name = $"Checkpoint {i:00}", TrackName = i <= 20 ? "Test track" : $"Circuit {i:00}", VehicleName = "Test car",
                    Pose = new(new(1, 2, 3), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)),
                }, directory);

            await page.SetViewportSizeAsync(1040, 680);
            try
            {
                await page.Locator(".workspace-nav [data-page=library]").ClickAsync();
                await Expect(page.Locator("#libraryCircuits .circuit-choice")).ToHaveCountAsync(13);
                await page.Locator("#libraryCircuits button").First.HoverAsync();
                await page.Mouse.WheelAsync(0, 200);
                await page.WaitForFunctionAsync("document.getElementById('libraryCircuits').scrollLeft > 0", options: new() { Timeout = 3000 });
                await page.Locator("#libraryCircuits button").Filter(new() { HasText = "Test track" }).ClickAsync();
                var editor = page.Locator("#editor");
                var cards = page.Locator("#checkpointCards");
                var checkpoints = cards.Locator(".checkpoint-item");
                await Expect(checkpoints).ToHaveCountAsync(21);
                await editor.EvaluateAsync("el => el.scrollTop = 0");
                await page.Locator("#libraryCircuits").EvaluateAsync("el => el.scrollLeft = el.scrollWidth");
                await page.Locator("#libraryCircuits button").Last.HoverAsync();
                await page.Mouse.WheelAsync(0, 2500);
                await page.WaitForFunctionAsync("editor.scrollTop >= editor.scrollHeight - editor.clientHeight - 1");
                var last = checkpoints.Last;
                if (!await last.EvaluateAsync<bool>("el => el.getBoundingClientRect().bottom <= editor.getBoundingClientRect().bottom"))
                    throw new Exception("Wheel over Circuits reached the editor bottom while the last checkpoint was still clipped. " +
                        await cards.EvaluateAsync<string>("el => JSON.stringify({ editorTop: editor.scrollTop, cardsTop: el.scrollTop, cardsHeight: el.clientHeight, cardsContent: el.scrollHeight })"));
                await Expect(last).ToBeInViewportAsync(new() { Ratio = 1 });
                await editor.EvaluateAsync("el => el.scrollTop = 0");
                await cards.HoverAsync(new() { Position = new() { X = 20, Y = 20 } });
                await page.Mouse.WheelAsync(4, 245);
                await page.WaitForFunctionAsync("editor.scrollTop > 0");
                await editor.EvaluateAsync("el => el.scrollTop = 0");
                await editor.FocusAsync();
                await page.Keyboard.PressAsync("End");
                await Expect(last).ToBeInViewportAsync(new() { Ratio = 1 });
                var choice = last.Locator(".checkpoint-choice");
                await choice.PressAsync("Enter");
                await Expect(choice).ToHaveAttributeAsync("aria-pressed", "true");
                await Expect(choice).ToBeFocusedAsync();
                return "Mouse wheel scrolls the circuit picker and reaches all checkpoints at the end of the picker; two-axis and keyboard scrolling also work at 1040×680";
            }
            finally { await page.SetViewportSizeAsync(1320, 900); }
        });

        await Check("horizontal-rails", async _ =>
        {
            const string catalogUrl = "**/api/session/catalog";
            const string lapsUrl = "**/api/recordings/laps";
            const string stateUrl = "**/api/state";
            await page.RouteAsync(catalogUrl, async route =>
            {
                var response = await route.FetchAsync();
                var catalog = JsonNode.Parse(await response.TextAsync())!;
                var cars = catalog["cars"]!.AsArray();
                for (var i = 1; i <= 10; i++)
                {
                    cars.Add(JsonSerializer.SerializeToNode(new
                    {
                        id = $"model-{i}", desc = $"Model {i:00}", isOwned = true, fullPathTree = $"2026, GT3, Model {i:00}"
                    }));
                    cars.Add(JsonSerializer.SerializeToNode(new
                    {
                        id = $"livery-{i}", desc = $"Test car livery {i:00}", isOwned = true, fullPathTree = "2026, GT3, Test car"
                    }));
                }
                await route.FulfillAsync(new() { Response = response, Json = catalog });
            });
            var lapCount = 16;
            const string previewUrl = "**/api/tyres/preview";
            await page.RouteAsync(previewUrl, route => route.FulfillAsync(new()
            {
                Json = new { live = new {
                    tyres = new { frontLeft = new { wearRaw = .9, carcassCelsius = 82, brakeCelsius = 360 } },
                    nominalMm = new[] { 4.0 },
                    damage = new[] { new { percent = 20, loss = Enumerable.Range(0,72).Select(i => i == 12 ? .72 : 0).ToArray() } }
                } }
            }));
            await page.RouteAsync(stateUrl, route => route.FulfillAsync(new()
            {
                Json = new { connected = true, rollingStartSupported = true, session = new { track = "Test track", vehicle = "Test car" } }
            }));
            await page.RouteAsync(lapsUrl, route => route.FulfillAsync(new()
            {
                Json = Enumerable.Range(1, lapCount).Select(i => new
                {
                    Id = $"lap-{i}", Number = i, Duration = 90 + i, Identity = new { Track = "Test track", Vehicle = "Test car" },
                    SegmentId = "session", HasSpeedEligiblePoints = true
                }).ToArray()
            }));
            await page.SetViewportSizeAsync(1040, 680);
            try
            {
                await page.ReloadAsync();
                await page.GetByRole(AriaRole.Button, new() { Name = "Car & livery" }).ClickAsync();
                foreach (var name in new[] { "Car models", "Liveries" })
                {
                    var rail = page.GetByRole(AriaRole.Group, new() { Name = name });
                    await rail.HoverAsync();
                    await page.Mouse.WheelAsync(0, 230);
                    await page.WaitForFunctionAsync("name => document.querySelector('[aria-label=\"' + name + '\"]').scrollLeft > 0", name);
                }
                var models = page.GetByRole(AriaRole.Group, new() { Name = "Car models" });
                var liveries = page.GetByRole(AriaRole.Group, new() { Name = "Liveries" });
                var livery = liveries.Locator("[data-livery=livery-8]");
                await livery.ScrollIntoViewIfNeededAsync();
                var liveryOffset = await liveries.EvaluateAsync<int>("el => el.scrollLeft");
                await livery.ClickAsync();
                await Expect(livery).ToHaveAttributeAsync("aria-pressed", "true");
                await Expect(livery).ToBeFocusedAsync();
                if (await liveries.EvaluateAsync<int>("el => el.scrollLeft") != liveryOffset || liveryOffset == 0)
                    throw new Exception("Livery rail lost its horizontal position when a livery was selected.");

                var model = models.Locator("[data-car=model-4]");
                await model.FocusAsync();
                var offset = await models.EvaluateAsync<int>("el => el.scrollLeft");
                await page.Keyboard.PressAsync("Enter");
                await Expect(model).ToHaveAttributeAsync("aria-pressed", "true");
                await Expect(model).ToBeFocusedAsync();
                if (await models.EvaluateAsync<int>("el => el.scrollLeft") != offset || offset == 0)
                    throw new Exception("Car model rail lost its horizontal position when the selected model was rerendered.");

                await page.Keyboard.PressAsync("Escape");
                await page.Locator(".workspace-nav [data-page=practice]").ClickAsync();
                await Expect(page.Locator("#modeCaptured")).ToBeCheckedAsync();
                var laps = page.GetByRole(AriaRole.Group, new() { Name = "Complete laps" });
                await Expect(laps.GetByRole(AriaRole.Button)).ToHaveCountAsync(lapCount);
                if (!await page.EvaluateAsync<bool>("""
                    () => {
                        const map = document.getElementById('practiceMap').getBoundingClientRect();
                        return [...document.querySelectorAll('.practice-list')].every(list => {
                            const box = list.getBoundingClientRect();
                            return box.top === map.top && box.bottom === map.bottom;
                        });
                    }
                    """))
                    throw new Exception("The map and checkpoint panels did not align with the overflowing lap rail.");
                await laps.HoverAsync();
                await page.Mouse.WheelAsync(120, 2);
                await page.WaitForFunctionAsync("document.getElementById('lapRail').scrollLeft > 0");
                await laps.EvaluateAsync("el => el.scrollLeft = 0");
                await laps.FocusAsync();
                await page.Keyboard.PressAsync("ArrowRight");
                await page.WaitForFunctionAsync("document.getElementById('lapRail').scrollLeft > 0");
                var lap = laps.GetByRole(AriaRole.Button, new() { Name = "Lap 10", Exact = true });
                await lap.FocusAsync();
                offset = await laps.EvaluateAsync<int>("el => el.scrollLeft");
                lapCount++;
                await page.EvaluateAsync("() => loadRecordedLaps()");
                await Expect(laps.GetByRole(AriaRole.Button)).ToHaveCountAsync(lapCount);
                await Expect(lap).ToBeFocusedAsync();
                if (await laps.EvaluateAsync<int>("el => el.scrollLeft") != offset || offset == 0)
                    throw new Exception("Lap rail lost its horizontal position on refresh.");
                await page.Locator("#modeCustom").CheckAsync();
                await page.Locator("#practiceTyresView").ClickAsync();
                await Expect(page.Locator("#flatSpotFL")).ToHaveValueAsync("0");
                await page.Locator("#tyreConditionFL").FillAsync("87");
                await page.Locator("#tyreTemperatureFR").FillAsync("72");
                await page.Locator("#brakeTemperature").FillAsync("310");
                await page.EvaluateAsync("() => preferencesWrites");
                await page.ReloadAsync();
                await page.Locator(".workspace-nav [data-page=practice]").ClickAsync();
                await Expect(page.Locator("#modeCustom")).ToBeCheckedAsync();
                await page.Locator("#practiceTyresView").ClickAsync();
                await page.Locator("#flatSpotFL").FillAsync("25");
                await Expect(page.Locator("#tyreSummary")).ToContainTextAsync("25% flat spot");
                await page.Locator("[data-wheel-mode=live]").First.ClickAsync();
                await Expect(page.Locator("#wearMapFL span")).ToHaveTextAsync("0.72 mm");
                await Expect(page.Locator("#spotValueFL")).ToContainTextAsync("20%");
                await Expect(page.Locator("#tyreConditionFL")).ToHaveValueAsync("90");
                await Expect(page.Locator("[data-wheel-mode=captured]").First).ToBeDisabledAsync();
                await Expect(page.Locator("[data-wheel-mode=custom]").Nth(1)).ToHaveAttributeAsync("aria-pressed", "true");
                await page.Locator("[data-wheel-mode=custom]").First.ClickAsync();
                await Expect(page.Locator("#flatSpotFL")).ToHaveValueAsync("25");
                await Expect(page.Locator("#wearMapFL span")).ToHaveTextAsync("0.63 mm");
                if (!await page.EvaluateAsync<bool>("() => [...document.querySelectorAll('#tyreSetup .tyre-wheel')].every(c => c.scrollWidth <= c.clientWidth + 1)")) throw new Exception("Wheel controls overflow");
                await Expect(page.Locator("#tyreConditionFL")).ToHaveValueAsync("87");
                await Expect(page.Locator("#tyreTemperatureFR")).ToHaveValueAsync("72");
                await Expect(page.Locator("#brakeTemperature")).ToHaveValueAsync("310");
                await page.Locator("#brakeTemperature").FillAsync("420");
                await page.Locator("#tyreSetup input[aria-label='Front left Brake °C']").FillAsync("380");
                await Expect(page.Locator("#tyreBrakeFL")).ToHaveValueAsync("380");
                await Expect(page.Locator("#tyreBrakeFR")).ToHaveValueAsync("420");
                await Expect(page.Locator("#brakeTemperatureValue")).ToHaveTextAsync("Mixed");
                await page.Mouse.ClickAsync(3, 3);
                await Expect(page.Locator("#practiceTyres")).ToBeHiddenAsync();
                await page.Locator("#practiceTyresView").ClickAsync();
                await Expect(page.Locator("#brakeTemperature")).ToHaveValueAsync("310");
                await Expect(page.Locator("#flatSpotFL")).ToHaveValueAsync("0");
                await Expect(page.Locator("#tyreBrakeFL")).ToHaveValueAsync("310");
                await page.Keyboard.PressAsync("Escape");
                await page.Locator("#modeLive").CheckAsync();
                await Expect(page.Locator("#tyreSummary")).ToContainTextAsync("Keep current");
                await Expect(page.Locator("#modeCaptured")).ToBeDisabledAsync();
                await page.EvaluateAsync("() => preferencesWrites");
                return "Car and livery wheel scrolling, native horizontal and keyboard scrolling on the lap rail, and focus and offset on rerender";
            }
            finally
            {
                await page.UnrouteAsync(catalogUrl);
                await page.UnrouteAsync(previewUrl);
                await page.UnrouteAsync(lapsUrl);
                await page.UnrouteAsync(stateUrl);
                await page.SetViewportSizeAsync(1320, 900);
            }
        });

        await Check("refresh-error", async host =>
        {
            await page.GetByRole(AriaRole.Navigation, new() { Name = "Workspace" })
                .GetByRole(AriaRole.Button, new() { Name = "Official Events" }).ClickAsync();
            var refresh = page.GetByRole(AriaRole.Button, new() { Name = "Refresh events" });
            await refresh.ClickAsync();
            await Expect(page.Locator("#workspaceOfficialStatus")).ToContainTextAsync("No RaceControl login");
            await Expect(refresh).ToBeEnabledAsync();
            await Expect(page.Locator("#officialWorkspaceEvents")).ToContainTextAsync("No cached events");
            return "Failed refresh displays the backend error, preserves an empty catalog and enables retry";
        });

        await Check("protected-recovery", async host =>
        {
            host.Protected = true;
            await page.ReloadAsync();
            await Expect(page.Locator("#launchModeBadge")).ToHaveTextAsync("EAC ON");
            await page.GetByRole(AriaRole.Navigation, new() { Name = "Workspace" })
                .GetByRole(AriaRole.Button, new() { Name = "Practice Teleport" }).ClickAsync();
            await Expect(page.Locator("#placeHint")).ToContainTextAsync("EAC on");
            foreach (var id in new[] { "placeBtn", "freshOnPlace" })
                await Expect(page.Locator("#" + id)).ToBeDisabledAsync();
            host.Protected = false;
            await page.ReloadAsync();
            await Expect(page.Locator("#launchModeBadge")).ToHaveTextAsync("EAC OFF");
            await Expect(page.Locator("#startButton")).ToBeEnabledAsync();
            return "Protected launch blocks memory actions and a direct-launch menu recovers without game access";
        });

        await Check("windows-access-popup", async host =>
        {
            var popup = page.GetByRole(AriaRole.Alertdialog, new() { Name = "Windows access denied" });
            host.DenyProcessAccess = true;
            await page.ReloadAsync();
            await Expect(popup).ToContainTextAsync("Windows denied access to Le Mans Ultimate. If LMU runs as administrator, restart it normally or restart Inactive Reset as administrator under the same Windows account.");
            var dismiss = popup.GetByRole(AriaRole.Button, new() { Name = "OK" });
            await Expect(dismiss).ToBeFocusedAsync();
            await dismiss.ClickAsync();
            await page.EvaluateAsync("refresh()");
            await Expect(popup).ToBeHiddenAsync();
            host.DenyProcessAccess = false;
            await page.EvaluateAsync("refresh()");
            host.DenyProcessAccess = true;
            await page.Locator(".workspace-nav [data-page=practice]").ClickAsync();
            await Expect(popup).ToBeVisibleAsync();
            return "Access denied shows a dismissible popup once per occurrence";
        });

        await Check("session-apply", async host =>
        {
            await page.GetByRole(AriaRole.Navigation, new() { Name = "Workspace" })
                .GetByRole(AriaRole.Button, new() { Name = "Session & Conditions" }).ClickAsync();
            var start = page.Locator("#builderStart");
            await Expect(start).ToBeEnabledAsync();
            var summaryToggle = page.GetByRole(AriaRole.Button, new() { Name = "Session summary" });
            await summaryToggle.ClickAsync();
            var summary = page.GetByRole(AriaRole.Complementary, new() { Name = "Session summary" });
            await Expect(summary).ToBeVisibleAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(summary).ToBeHiddenAsync();
            await Expect(summaryToggle).ToBeFocusedAsync();

            var builder = page.Locator("#setupPanel");
            var clock = builder.GetByLabel("Practice start time", new() { Exact = true });
            await clock.FillAsync("16:45");
            await Expect(builder.GetByRole(AriaRole.Slider)).ToHaveValueAsync("1005");
            await Expect(start).ToBeDisabledAsync();
            await builder.GetByRole(AriaRole.Button, new() { Name = "Reload from LMU", Exact = true }).ClickAsync();
            await builder.GetByRole(AriaRole.Button, new() { Name = "Are you sure?", Exact = true }).ClickAsync();
            await Expect(clock).ToHaveValueAsync("");
            await Expect(start).ToBeEnabledAsync();

            await page.GetByRole(AriaRole.Button, new() { Name = "Session & time" }).ClickAsync();
            var timing = page.GetByRole(AriaRole.Dialog, new() { Name = "Session & time" });
            var duration = timing.GetByRole(AriaRole.Spinbutton, new() { Name = "Practice duration" });
            await duration.FillAsync("61");
            await duration.PressAsync("Tab");
            await timing.GetByRole(AriaRole.Button, new() { Name = "Done" }).ClickAsync();
            await Expect(start).ToBeDisabledAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Session & time" }).ClickAsync();
            await Expect(duration).ToHaveValueAsync("61");
            await duration.FillAsync("72");
            await duration.PressAsync("Tab");
            await page.Mouse.ClickAsync(3, 3);
            await Expect(timing).ToBeHiddenAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Session & time" }).ClickAsync();
            await Expect(duration).ToHaveValueAsync("61");
            await duration.PressAsync("Escape");
            await Expect(timing).ToBeHiddenAsync();
            if (host.Menu.Writes != 0) throw new Exception("Editing the draft changed the LMU menu.");
            await page.GetByRole(AriaRole.Button, new() { Name = "Apply session" }).ClickAsync();
            await Expect(page.Locator("#builderStatus")).ToContainTextAsync("Session applied");
            await Expect(start).ToBeEnabledAsync();
            if (host.Menu.PracticeLength != 61) throw new Exception("LMU did not receive the practice duration.");
            var qualify = page.GetByRole(AriaRole.Checkbox, new() { Name = "Enable Qualifying" });
            var qualifyTile = builder.Locator(".stage-switch").Filter(new() { Has = qualify });
            await Expect(qualify).Not.ToBeCheckedAsync();
            var offFill = await qualifyTile.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
            await qualifyTile.GetByText("Qualifying", new() { Exact = true }).ClickAsync();
            await Expect(qualify).ToBeCheckedAsync();
            if (await qualifyTile.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor") == offFill)
                throw new Exception("Enabling Qualifying did not change the tile's fill.");
            await Expect(page.Locator("#builderDetail")).ToBeHiddenAsync();
            await qualify.PressAsync("Space");
            await Expect(qualify).Not.ToBeCheckedAsync();
            return "Draft timing stays local until Apply and Start remains a separate action";
        }, expectedWrites: 1);
    }
}
