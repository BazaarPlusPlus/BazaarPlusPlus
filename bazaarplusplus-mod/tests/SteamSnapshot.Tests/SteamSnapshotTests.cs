using System.Text;
using BazaarPlusPlus.SteamSnapshot;
using SteamKit2;
using Xunit;

namespace SteamSnapshot.Tests;

public sealed class SteamSnapshotTests
{
    private const string MacData = "TheBazaar.app/Contents/Resources/Data";

    [Fact]
    public async Task Connection_retries_disconnect_and_timeout_before_succeeding()
    {
        var attempts = 0;
        var waits = new List<TimeSpan>();
        var result = await SteamSession.RetryConnection(
            () =>
                ++attempts switch
                {
                    1 => Task.FromException<int>(new IOException()),
                    2 => Task.FromException<int>(new TimeoutException()),
                    _ => Task.FromResult(42),
                },
            wait =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            }
        );

        Assert.Equal(42, result);
        Assert.Equal(3, attempts);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)], waits);
    }

    [Fact]
    public async Task Connection_rethrows_the_last_failure_after_three_attempts()
    {
        var attempts = 0;
        var last = new TimeoutException();
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            SteamSession.RetryConnection(
                () => Task.FromException<int>(++attempts == 3 ? last : new IOException()),
                _ => Task.CompletedTask
            )
        );

        Assert.Same(last, error);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Connection_does_not_retry_a_rejected_login()
    {
        var attempts = 0;
        var rejected = new InvalidOperationException(
            SteamLogin.DescribeFailure(EResult.RateLimitExceeded)
        );
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SteamSession.RetryConnection<int>(
                () =>
                {
                    attempts++;
                    throw rejected;
                },
                _ => Task.CompletedTask
            )
        );

        Assert.Same(rejected, error);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Select_keeps_the_version_file_and_the_managed_directory_beside_it()
    {
        var files = SnapshotFiles.Select([
            $"{MacData}/globalgamemanagers",
            $"{MacData}/globalgamemanagers.assets",
            $"{MacData}/Managed/Assembly-CSharp.dll",
            $"{MacData}/Managed/Sub/Other.dll",
            $"{MacData}/StreamingAssets/Managed/Decoy.dll",
            "TheBazaar.app/Contents/MacOS/TheBazaar",
        ]);

        Assert.Equal(
            [
                new SnapshotFile($"{MacData}/globalgamemanagers", "Data/globalgamemanagers"),
                new SnapshotFile(
                    $"{MacData}/Managed/Assembly-CSharp.dll",
                    "Data/Managed/Assembly-CSharp.dll"
                ),
                new SnapshotFile($"{MacData}/Managed/Sub/Other.dll", "Data/Managed/Sub/Other.dll"),
            ],
            files
        );
    }

    [Fact]
    public void Select_reads_a_backslash_listing_and_keeps_the_depot_name()
    {
        var files = SnapshotFiles.Select([
            @"TheBazaar_Data\globalgamemanagers",
            @"TheBazaar_Data\Managed\Assembly-CSharp.dll",
        ]);

        Assert.Contains(
            new SnapshotFile(
                @"TheBazaar_Data\Managed\Assembly-CSharp.dll",
                "Data/Managed/Assembly-CSharp.dll"
            ),
            files
        );
    }

    [Fact]
    public void SelectCardArt_keeps_the_catalog_and_the_card_skill_encounter_and_hero_bundles()
    {
        const string Data = "TheBazaar_Data";
        var files = SnapshotFiles.SelectCardArt([
            $"{Data}/globalgamemanagers",
            $"{Data}/Managed/Assembly-CSharp.dll",
            $"{Data}/StreamingAssets/GameData.db.zip",
            $"{Data}/StreamingAssets/aa/catalog.bin",
            $"{Data}/StreamingAssets/aa/settings.json",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/card_vanessa_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/card_vfx_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/cardback_spring_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/cardframes_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/combat_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/materials_fx_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/merchant_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/heroobjects_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/ui_sprite_atlas_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_assets_thebazaar_art_mainmenu_heroselect_hero_button_vanessa.png.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_karnok_icon.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/fonts_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/ui_gameplay_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/ranks_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_trophy_diamond_tui.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/shaders_cards_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/skills_assets_all.bundle",
            $"{Data}/StreamingAssets/aa/StandaloneWindows64/textures_fx_assets_all.bundle",
        ]);

        Assert.Equal(
            [
                "Data/globalgamemanagers",
                "Data/StreamingAssets/aa/catalog.bin",
                "Data/StreamingAssets/aa/StandaloneWindows64/card_vanessa_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/card_vfx_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/cardframes_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/combat_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/materials_fx_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/merchant_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/heroobjects_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/ui_sprite_atlas_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_assets_thebazaar_art_mainmenu_heroselect_hero_button_vanessa.png.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_karnok_icon.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/fonts_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/ui_gameplay_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/ranks_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/defaultlocalgroup_assets_trophy_diamond_tui.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/shaders_cards_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/skills_assets_all.bundle",
                "Data/StreamingAssets/aa/StandaloneWindows64/textures_fx_assets_all.bundle",
            ],
            files.Select(file => file.Target)
        );
    }

    [Fact]
    public void SelectCardArt_includes_external_art_without_downloading_unrelated_skins()
    {
        const string Prefix = "Data/StreamingAssets/aa/StandaloneWindows64/";
        string[] art =
        [
            "card_vanessa_assets_all.bundle",
            "cardframes_assets_all.bundle",
            "heroobjects_assets_all.bundle",
            "clock_assets_all.bundle",
            "encounter_day0_assets_all.bundle",
            "encounter_day11_assets_all.bundle",
            "achievements_assets_all.bundle",
            "defaultlocalgroup_assets_assets_shaders_wip_vanessa_octopus_flat_octopus.png.bundle",
            "skin_doo_01_assets_all.bundle",
            "skin_dooley_assets_all.bundle",
            "skin_van_01_assets_all.bundle",
            "skin_vanessa_assets_all.bundle",
        ];
        string[] expected =
        [
            "Data/globalgamemanagers",
            "Data/StreamingAssets/aa/catalog.bin",
            .. art.Select(name => Prefix + name),
        ];
        var files = SnapshotFiles.SelectCardArt([
            .. expected,
            Prefix + "skin_karnok_assets_all.bundle",
        ]);

        Assert.Equal(expected, files.Select(file => file.Target));
    }

    [Fact]
    public void SelectCardArt_refuses_a_depot_with_only_effects()
    {
        Assert.Throws<InvalidDataException>(() =>
            SnapshotFiles.SelectCardArt([
                "TheBazaar_Data/globalgamemanagers",
                "TheBazaar_Data/StreamingAssets/aa/catalog.bin",
                "TheBazaar_Data/StreamingAssets/aa/StandaloneWindows64/textures_fx_assets_all.bundle",
            ])
        );
    }

    [Fact]
    public void SelectCardArt_refuses_a_depot_without_the_catalog()
    {
        Assert.Throws<InvalidDataException>(() =>
            SnapshotFiles.SelectCardArt([
                "a/globalgamemanagers",
                "a/StreamingAssets/aa/x/card_mak_assets_all.bundle",
            ])
        );
    }

    [Theory]
    [InlineData("a/globalgamemanagers", "b/globalgamemanagers", "a/Managed/Assembly-CSharp.dll")]
    [InlineData("a/Managed/Assembly-CSharp.dll", "a/other", "a/more")]
    [InlineData("a/globalgamemanagers", "a/Managed/Other.dll", "a/more")]
    [InlineData("a/globalgamemanagers", "a/../Managed/Assembly-CSharp.dll", "a/more")]
    [InlineData("a/globalgamemanagers", "C:/Managed/Assembly-CSharp.dll", "a/more")]
    public void Select_refuses_a_listing_it_cannot_trust(string first, string second, string third)
    {
        Assert.Throws<InvalidDataException>(() => SnapshotFiles.Select([first, second, third]));
    }

    [Fact]
    public void Read_returns_the_branch_build_and_depot_manifests()
    {
        var state = BranchState.Read(Product()["depots"], "public", [1617401, 1617402]);

        Assert.Equal("26443971", state.Buildid);
        Assert.Equal(1793832079, state.UpdatedAt);
        Assert.Equal(8272434544826088728UL, state.Manifests[1617401]);
        Assert.Equal(3065482850319556123UL, state.Manifests[1617402]);
    }

    [Fact]
    public void Read_refuses_a_branch_or_depot_that_Steam_does_not_show()
    {
        Assert.Throws<InvalidDataException>(() =>
            BranchState.Read(Product()["depots"], "staging", [1617401])
        );
        Assert.Throws<InvalidDataException>(() =>
            BranchState.Read(Product()["depots"], "public", [1617403])
        );
    }

    [Fact]
    public void A_saved_login_round_trips()
    {
        var login = new SteamLogin("account", "refresh");

        Assert.Equal(login, SteamLogin.Parse(login.ToJson()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("secret-value-not-json")]
    [InlineData("{\"account\":\"a\"}")]
    public void A_bad_login_fails_without_repeating_its_value(string? value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => SteamLogin.Parse(value));

        Assert.Contains("just mod::steam-login", error.Message);
        Assert.DoesNotContain("secret-value", error.Message);
    }

    [Theory]
    [InlineData(EResult.AccessDenied)]
    [InlineData(EResult.Expired)]
    [InlineData(EResult.InvalidPassword)]
    public void A_rejected_login_names_the_step_that_renews_it(EResult result)
    {
        Assert.Contains("just mod::steam-login", SteamLogin.DescribeFailure(result));
    }

    [Theory]
    [InlineData(EResult.AlreadyLoggedInElsewhere)]
    [InlineData(EResult.ServiceUnavailable)]
    [InlineData(EResult.TryAnotherCM)]
    public void A_passing_failure_does_not_ask_for_a_new_login(EResult result)
    {
        Assert.DoesNotContain("just mod::steam-login", SteamLogin.DescribeFailure(result));
    }

    [Fact]
    public void An_access_code_is_found_by_branch()
    {
        var passwords = BetaPasswords.Parse("{\"staging\":\"code\"}");

        Assert.Equal("code", passwords.For("staging"));
        var missing = Assert.Throws<InvalidOperationException>(() =>
            passwords.For("public_test_realm")
        );
        Assert.Contains("public_test_realm", missing.Message);
        Assert.DoesNotContain("code\"", missing.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("secret-value-not-json")]
    public void Bad_access_codes_fail_without_repeating_their_value(string? value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => BetaPasswords.Parse(value));

        Assert.Contains(BetaPasswords.EnvironmentVariable, error.Message);
        Assert.DoesNotContain("secret-value", error.Message);
    }

    private static KeyValue Product()
    {
        const string text = """
            "appinfo"
            {
                "depots"
                {
                    "branches"
                    {
                        "public" { "buildid" "26443971" "timeupdated" "1793832079" }
                    }
                    "1617401" { "manifests" { "public" { "gid" "8272434544826088728" } } }
                    "1617402" { "manifests" { "public" { "gid" "3065482850319556123" } } }
                }
            }
            """;
        var product = new KeyValue();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        Assert.True(product.ReadAsText(stream));
        return product;
    }
}
