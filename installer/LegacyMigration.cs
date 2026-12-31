using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// 只识别游戏目录内、能由已知发行物核对的文件。不执行外部安装器，不从第三方记录读取路径。
internal static partial class Installer
{
    private const string Main = "WoH.exe";
    private const string Steam11 = "7a718cfca3fccafd9d7984e41206473a6152098d6e0f7374c52abf1581b6ad9a";
    private const string Steam12 = "59ba31018c67aa022e78b6e42ab131440bed65f46e1eee645fe159d9b3694482";
    private const string Proxy = "d3d9.dll";
    private const string OldBat = "双击此文件启动，否则修正不会生效.bat";
    private const string WoH2 = "b84a42ea8017e5f945b78c303242851daa3db4165c7b509f848a7af4d8af8fbc";
    private static readonly string[] Launchers = {
        WoH2,
        "0403d406c39c46410fcf8cced6a8347a7c7c1e5ad21af242aad7fee1070647c7",
        "5e5e53cff3bba099412aaf5fab047fabf274dbed452b247ffc6407f4e4343f8f"
    };
    private static readonly Dictionary<string, string[]> Extras = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) {
        { Proxy, new[] {
            "7201b142dce91c8354cf6c02723637ff7cf641d000f4138e78ba130139478af2",
            "330d9ce79511ef36da8c4c6aa9901d39357074a463d1af92f4a9369e64802cc0",
            "78f3b222fcdfed4f3f3248184a535dffd045b5891d44a7b9774021943564ab92" } },
        { "Yozora.bin", new[] {
            "bc55ad0de2d14c476255ceea82db601c67d751369136b7d6333e59ca69b3faf4",
            "f4725f0597fccbfa42498cab67f7cb839d95ef5e94a2beb68e33e8cfe580474b" } },
        { "Yozora-TC.bin", new[] {
            "cc2bdf905323da7415868fb212bde82b8366e2aac168e7b3efe417f205ff1912",
            "191da259ee78d7950f296d63708f6f88a539a85b84561dd60a38ef56c241085f" } },
        { "woh_data.dll", new[] { "e940e6056d36a12dcb7660af6e0b38ed7195319360b337ff16b0edc3af276bcc", "3abc69fecd014b5bf5cc05b511c90c81749fedc7f6b2df543145e6395c0a1316" } },
        { "WoH.steam.exe", new[] { "05f4ea4b12229543b7d56321c9e2c55040ce74926289f16cff678ae44ef0b45b" } },
        { OldBat, new[] { "0cbc4be9e52bc44836bf2b1a3e9c5aef8ed4cf4b64d99056af7e5a7ace1512c0" } },
        { "steam_appid.txt", new[] { "689c9d92a6b8ce451fd0b2b796166f1bca9dee1b4c2a8edcc6773e8bb4c854bd" } },
        { "WoH.runtime.exe", new[] { Steam12 } },
        { @"fonts\font_replace-1.bin", new[] { "0c198cd90b99b4ff5588e075a8f50dbfbb2b7055912beeb2571284fe805993fa" } },
        { @"fonts\font_replace-10.bin", new[] { "e151fc4cef3ad4ba5baf4b438b6c99bd3a38475caf3f7fb9ba20dbff44d2e07c", "d6fba5d0bc81648d04940146a2963413f97901abb6935c888f5d653c4825db4f" } },
        { @"fonts\font_replace-11.bin", new[] { "95539b6224fa64262a1fb5df70c2ed0fb8134991e0efe941786c2f22bfa1ebaa", "db1785cdfa8304c0e2084f3bdbffdbd3622dfa0a038ffd596e2faefee6779309" } },
        { @"fonts\font_replace-12.bin", new[] { "85bb6443ebefe024c8c3adfe54aadd3b7d950c4138cd62babb57e367d60d0519", "71ad3fd695cd4da25691ebd7e087ee26137c3b4fb8ce26c1b48d73928e58f098" } },
        { @"fonts\font_replace-13.bin", new[] { "d215aa5acfef36e3c3c716c190faea45da83911dc91b65abd889dc33f4c7ff50", "90a626d9083c0a9a8b5d5cde3b0574974f99c1fd7665c0db98ba2016321c0159" } },
        { @"fonts\font_replace-14.bin", new[] { "b0eb097b686e5c4b94e076f82566da7af444bcde3399fb6961cd300ce99333d6", "b52a2a72b94197b021b3356a62f51b38feafbf08600014d10202088d97fdd784" } },
        { @"fonts\font_replace-15.bin", new[] { "f65f899d7578342b604b7e84a52a00eafe0860aec9dd1d0a1dcaa512034d265e", "d5576518f96d705f758fd4cf85d8169e956921df2fe89baff75c31c530631edf" } },
        { @"fonts\font_replace-16.bin", new[] { "a4c16d9a023ae1c3817c624c6fafcc9d342fe0749873f363ebeb1e797d1a6a69", "10a5e72983656f2cd9fbd9ca945a6373e740ba844322e2f33bb7fc3ddc7a7d0c" } },
        { @"fonts\font_replace-17.bin", new[] { "25fc1fa169d8ecf2f658e2ed11547e2993185c7b5ceffda39bcc9e2303582989", "423e164b4c1474d196bcb5fe575254d5ae1cb9233895d36c29f236aa7a85b792" } },
        { @"fonts\font_replace-18.bin", new[] { "1d6fb2e86a3e7d9e6a773012b428047e9e47f4e0c8a5b1d0d21dc496066ee990", "002a92dbf9cf02189a5f612fb5c7e572ff86c6b2089b9aafff6eee7bd3534ad9" } },
        { @"fonts\font_replace-19.bin", new[] { "922f03db127b39e9b58dbf4fe4f4d81c6a719461b5055603bef3c246c7b9bb30", "557895a95db06058a48c687ac9c29fbab3a70c5ce9a263436f125b781ded5d88" } },
        { @"fonts\font_replace-2.bin", new[] { "fbd6086a69ee9281999c9ee8d5e49394991d3aaeb52a5e29ff74326b9dc297f1" } },
        { @"fonts\font_replace-20.bin", new[] { "c59343eef437b23cedd18959620047a0bdac17b95b8551e536b50dbbe17d54f6", "dc2d23135c941fb4f4c27c6163e46d6bacf2ac2fb29448ab45b73f75036eaa98" } },
        { @"fonts\font_replace-21.bin", new[] { "e3c5620002509ed0043ce05a59bef5e7eee5d52fbc11cd4978ba43b997e99c30", "48b1b15edc3f70333bcebd06d9d85e5a0ba0702e40c12b6c5f1db81c3efda881" } },
        { @"fonts\font_replace-22.bin", new[] { "aaa0e2d0ba753c9308d84707639dcb5d2ab9fbae1421738ce7aeb84793ed96ca", "b48b1f40470b0d2819ca6be71feefaa25efe3fa40532e1c57401f1e93a386662" } },
        { @"fonts\font_replace-23.bin", new[] { "efb532c62beab1f002458c039eaae09810a17e6f57f7f6e66ffc32f49ac208e0", "e8bcd6af9f7d62df81c0bb93a29754e007c674c961001d86941ae40b8606a4a1" } },
        { @"fonts\font_replace-24.bin", new[] { "85a2e22e3a38bf62c060da8f73b9e9e24872b6c7bfbc778667d7cd25f0f3ab1f", "7bcb8a2c8ade887fb53d4f6754354c590e05b4b19fe492de7a666cbcb8bc085a" } },
        { @"fonts\font_replace-25.bin", new[] { "a5f9333ab91a1966fee5f89e82e6de5673e7b890d484bc4c116990b69a4adc10", "2f9dbc94870db94a2def972da9d8cc374e7b7ac5e918c747c91b56aae6a5e6bb" } },
        { @"fonts\font_replace-26.bin", new[] { "7717ecd2b90d7e3f3e541b53482565daf0543b9a70e4c3986145aea14a7232ce", "2caf359039b79ab794ade426e871b9b1d5fa1ae1068eec22e8e2ef5046e82888" } },
        { @"fonts\font_replace-27.bin", new[] { "9f6e4d50f6ae2be41ea7b3b2893672ecc13abed1eb22f272a53336eda7ade124", "59e31dc48f047dfe9f1276a97b607e0fdd9536276aea8d792e67892daf42ed97" } },
        { @"fonts\font_replace-28.bin", new[] { "2581fbfcb1cdbb286abc1ab483e6d61b222cfbd6e70b8995e14551b6dd44f026", "0d05c20d21795a69161730e9aa343746911905446c24bb440b222c8d0d59fb78" } },
        { @"fonts\font_replace-29.bin", new[] { "dd90e149277c290b48110f9d1ae6198e1e5c613163716577b63e641af6db0194", "1056669f628afb1232de50c0dbaf45b1e9de9bcbd7399a339a95aeec41457289" } },
        { @"fonts\font_replace-3.bin", new[] { "e3551cefa85102c69622a6cc491ba59afa9920f06fc21242e81c9d118cb47193", "3f53e7e0c7db961e7f7767a52bab7d4ea8a1defc77db0b3be6a51c6b809c519e" } },
        { @"fonts\font_replace-30.bin", new[] { "28d42ea03244084311084a6b1959271bb2328f1ebfb1d8e9cfe4f11956f973f8", "285d78c23ecb8c2549d2b8e4b354a2ea01cb42dc33735dc1fdd92ae29c182820" } },
        { @"fonts\font_replace-31.bin", new[] { "7dcd9e3646e8ee833301d05f2612ea83058b31375cd3b28d1941f51996b35a8e", "67a0363f595f38bdec7f3929f9e78ee7dd318acbece3c674028607842104ee65" } },
        { @"fonts\font_replace-32.bin", new[] { "e197d7d1f8952b99ee54ddfe0a9d35d851d294e55cb0916a4a099bab495e39a6", "c4be09e59d9fff495c6bcacc6c42a12e421d7bf89ca1f3c4bc362434e870c975" } },
        { @"fonts\font_replace-33.bin", new[] { "d8fa158baea82bca8c4d1d5fec49cada4953df9605bdc487fd167541ab4c8176", "ea43436ba04936efb510c9f5ed66e8c1b3efebccee1b0cde821139cb5c0e1468" } },
        { @"fonts\font_replace-34.bin", new[] { "041804b78ec070e5962efab34f7554b5eabcb5e4256167b949b50d8bf5742924", "5054d3e846bca92fa567450289c5bf6f9765e5314b88abefb2abaa56cb734d6f" } },
        { @"fonts\font_replace-35.bin", new[] { "a8d75def188ac42e164c1af88494de4c6535a25ad0f2d1c5fbca955dc506c19a", "6147e63732a3d0bba1067d5218ce327548de7cf1c88645eb87fe9f7eb90b8907" } },
        { @"fonts\font_replace-36.bin", new[] { "14591a230b0bc968a2650799035dc48f55ac7114e435719cb352a63bd0190232", "1383673642fc177d3e0dadb0f7323d985ae43e5703deffc0a976cf2a75464155" } },
        { @"fonts\font_replace-37.bin", new[] { "be9dbcc7d22b8a574fc9d4ca5c229caf8e1bc90424ee9869ba725e44b0311efe", "d129c16ef5409c76ccb16fb1f3c944dcc442bb761c8ffcf188cafdbad1a4eed6" } },
        { @"fonts\font_replace-4.bin", new[] { "912164ce0c6d73249fb78823e8d78285f18feebad5bf5916b8119fe5f846e22e", "67cac825d7030b8ee9912b761705d64a7b565aff96fc2e5da7dee8f344fab140" } },
        { @"fonts\font_replace-41.bin", new[] { "1b7ecc444373deb0fe7c5d25fa70433569fb6b60a79a74afaab58b18b99a0f85", "dc693b575fa820ea0885b1b3d6c9b33029e2997441c16c9ce6915dce87df35c4" } },
        { @"fonts\font_replace-42.bin", new[] { "ee80f5cdf6a080cbc166a78f1b23a052c009e7a146dd1816db3e9ce0aef0c147", "e665df9eb30b2a3bdfebfdad363ee0734f7bf68a234a6225255de216bfaf196c" } },
        { @"fonts\font_replace-43.bin", new[] { "152971582c94d73c845b7fe80d791eca2f214d25ece8d61c113835e20dbadee1", "3b9f70ceeb8fd473efd497c2f339ae3fd06249384096587ff6fc7285314132b2" } },
        { @"fonts\font_replace-44.bin", new[] { "da7a4cebf7de39525ba00960c442215353e9f2bae6bb2bacf639c8b0135fb4b2", "f5d86920fd07129ee8cf5f55eae54bb8c606773bdb3e929c490cb0e5933b6bb0" } },
        { @"fonts\font_replace-45.bin", new[] { "647c382308162da1ee962d39d15a672acdb9be755f65c4182a7547c240f606b2", "b72b17a7cb56a70baa85093e1323bf3d2d1a1ae54d736f777da37c6601a5fdf4" } },
        { @"fonts\font_replace-46.bin", new[] { "624bd93103962ee59334ec14a61c333810e90ee87b4a260b77070fb957b1a683", "e636a7992f196742ddce2823be7c905ae0eb7d66aae0f1f8ba591c111bc3342d" } },
        { @"fonts\font_replace-47.bin", new[] { "9f50e999f3c4e5c9e802db37a45d82ad3c533057adb5dd049297c2855ac01277", "acbd5f91de6001a89422a9e5c51f516cb29c98b8c0070bac2621a30855970e8b" } },
        { @"fonts\font_replace-48.bin", new[] { "dac383f0ef44b5c2c71292388343cb2cdf081f5df2ce3422e01165a3114aacb6", "c225fe3d02f2da80b3d8e331ae562e634c59323ed8c3c9d9431e0c55d2a209b7" } },
        { @"fonts\font_replace-49.bin", new[] { "d29a98bf8970637860f158546ed9acf8788680f7af6f83bea423a6ad94db0cc8", "29a31871955bb12f819822f471629e7510e7aa77b62961379084a1bbbb7803b1" } },
        { @"fonts\font_replace-5.bin", new[] { "bdf84dcce62535ef9ba4dee4d8654ba63c004be1f8366ab36eefe4a4f7dd5376", "4a30e2846a72feb6055f3b3a32cfd6811aabb7732811b21b1ba671063b201b17" } },
        { @"fonts\font_replace-50.bin", new[] { "e475ca3bc9e5d679455f8251e85f10ef4e3a40bd2e04c1607e38b9ad51c4c446", "396f84518992624f33d8162453767e761fb49f6e03c15d5de63a1c917cf5696c" } },
        { @"fonts\font_replace-51.bin", new[] { "af2e60851f786a4e2c05adf415dcf519945ca72c339f9cd00d0df5ccc3d9c937", "ab19f70c946f63e70a2b5b533a66ad5671e3438cf163fbc4f4cd676a8d3ff2cf" } },
        { @"fonts\font_replace-52.bin", new[] { "a15b5562842b2d941ad050da802c5a6fdd923921a834bfc371aef6bcc3c98229", "b104ffc854e19de1bbf8c027ad13d4aa018ecd21c387a6baffd3668dec1ae1a7" } },
        { @"fonts\font_replace-53.bin", new[] { "df9ec99fef293063bfa8ce53dc697e5512a13ff3daedab824b310941e864782f", "c70a155087ce50e8a1f09c87a29794f5d5c9d11614a68fd0a5f3170e69083dc2" } },
        { @"fonts\font_replace-6.bin", new[] { "6a10d4ec499b28888edc32fb0d240358149d6706461474562f7bc5bf68dc6725", "a75b7169e3f2e7ab65494d7c3526cb480d3ef21a3d2c57054fc067f9baffc945" } },
        { @"fonts\font_replace-7.bin", new[] { "875dab88aa38922b69c2bf719d4d4e2792313e8acbfe970706d0847bc729fcb9", "db15b7ea17af8ab2415ba300306c170c7d646b685e979a1d0d5324ba14b99587" } },
        { @"fonts\font_replace-8.bin", new[] { "17595a8821723d1f9319a8618bff833a80b00dc64f0ed443459b61526af03c5e", "0b511bbe3a0bba45d7eddea5de165521be3e85abe30a420dd072df2a314641cc" } },
        { @"fonts\font_replace-9.bin", new[] { "7e19e6823184711845abd1c6353170243210568c37ea64db6a2c91a6626027e8", "af51a551dad25a2c242bda9da27968c613ca19c38a2ad7f9e5481757c0d0a749" } },
        { @"fonts\remapped.txt", new[] { "996b4f9561c3e1b6f4b2813510d6afecfc1bf454a8917f912703825b3781adf4", "092e7a413fd8869748d4a9301b19f1bae3c757a2957167fe4baa126757888560" } },
        { @"chapters\img0416.mzp", new[] { "58f68e25b150a6ee50f690a0071ebcfa046a707bb65555c6de6fe75264e733d6" } },
        { @"chapters\img0417.mzp", new[] { "f87b6ceda830571e3a409f29a4425c1c4094e12328ef2668bd9e160055e5a0a3" } },
        { @"chapters\img0420.mzp", new[] { "f4a37017693633dc9c40cae83f0c8f6dcc7e4ceffcfd02feeee0be9da452d436" } },
        { @"chapters\img0421.mzp", new[] { "eb0127600773804534bb86b17b0c2c80dbfb5b78a77cbeb21a2dea7b8a6939a3" } },
    };
    // 仅已识别的同版构建允许用现有字库、剧本替换简中条目。输出仍须吻合整包校验值。
    private static readonly Dictionary<string, string> Known = new Dictionary<string, string> {
        { "5f24a937340eb381a64caa87e8c33a1b730fb53ee56b0fab996a5381fbe8bc03", "MahoyoCHS" },
        { "0c29a2f662784b6b37fcb583576c36136d97055a04a03ba640f8bcd328faa2ea", "MahoyoCHS" },
        { "bf95567bfb8d652241239f1518e6a92905d67515d31aa77906b5da9fcf7afba6", "MahoyoCHS" },
        { "376840dff8f150c72bbc6e41a77fa3f579fe3fddcf2ed22cb997908237088b47", "MahoyoCHS" },
        { "e978a9a26c508155361621637f22407b18851f311ae61c22d93a8b738ea43d94", "MahoyoCHS" },
        { "88d30c4a428e6d9deb36118c4a8639579de70e210212ed3226f61df7de5914f9", "MahoyoCHS" },
        { "9288765c8459adee70be0520a93ff7fd50ebe1a490cb002d781ed733881a745e", "MahoyoCHS" },
        { "5ef74e79c48f914302b146707388b82958084bb9bb1b117d3ac44dbbdec7fc83", "MahoyoCHS" },
        { "2ebcf450001f62eb9b1179443682854f601465d0f3f05fc7218f6f55dca08735", "MahoyoCHS" },
        { "a78870cd6d6b6ec55b0d84bfc42961a4668837abee4489c86b7c6e6a21fcc9ec", "MahoyoCHS" },
        { "a9e7d1dd567a623779af1134e383d05c79faa3a4a39e55098dd9e80e46e8069a", "MahoyoCHS" },
        { "dcc5cc36ae0571e5f732d8894484f6c32b9e541c8b1865116da373fbd24769db", "MahoyoCHS" },
        { "4df23f80bd97ff37168abfc2c1577f4630f03e18024d27419420b7f68d0bbbbe", "MahoyoCHS" },
        { "94b7363d47cdfcc14cc0d5c726a2ecac0ecb5b4961a8cb389c0d3deacd1a8834", "MahoyoCHS" },
        { "58c9450e911d49055001642e3d9d26087fceb58e7b01fc61ec7692f4c9cba4e9", "MahoyoCHS" },
        { "c3a2ccb0af309c6b0d5039b7fe2c2c2a89464a62ecaa5d7ba04068b93dffc0bf", "MahoyoCHS" },
        { "5325fdfb3781062a637ab567297bdcc7d24029a77aaf515adbc7a50a1074e0d3", "MahoyoCHS" },
        { "35a482433670f6e53c7f5718e568d88acdd10b0951b0a4558d5dc74192719598", "MahoyoCHS" },
        { "be9981c858fa6343293bd33edcd1c9639f979fb324f8a8f9d06981fc948dadb4", "MahoyoCHS" },
        { "ba52a4fd0ec0337503f5aef7c638fd7b64691eaa34f1f9ddf19e9cf351263238", "MahoyoCHS" },
        { "225efe04f87daa048ffb804a01a18957fae04e2bc6d02c5ca0b8f474ed6171af", "MahoyoCHS" },
        { "f07b2afac3f7d3705b525eaa8b3646cf8fa4659e0fc2e557ac92e27a87f47ea8", "JamYiz" },
        { "4dd30d32a9403483ca4cbfc5d4ddb816ff37644a34d25af236d5e74c798e5c4a", "JamYiz" },
        { "e9584a7e54f6e8d19fcd92e45d5ffa4391dd400e7757eb1aa5ebba6e93fe99b2", "Yozora" },
        { "f18a877a1699416f946545a34f5d566556abc6c329c39b0af9d582ec45cc62e3", "Yozora" },
        { "b4134dbbd681ca1a2c76a0082e9e7d699429a66344a24234a0f8daee74877249", "Yozora" },
        { "ae6a38436ba81179c47ae93302c49a06b1404e8c14fca313cfdba1daa93805cc", "Yozora" },
        { "57477b3ac9e1c482d5aea071bbec9ecfd019f3d95592b995f644ff0c44785933", "Yozora" },
        { "80e7b88a81bcc84719c0128751b35e90c2753eda6ab2576127da92b4ff65bebd", "Yozora" },
    };

    private static string CheckPath(string path)
    {
        Require(path.Length <= 259, "目录路径过长，请将游戏放到较短的路径后重试。");
        for (string p = path; !String.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            FileAttributes flags;
            try { flags = File.GetAttributes(p); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            Require((flags & FileAttributes.ReparsePoint) == 0, "为保护其他目录，请使用真实文件和目录：" + p);
        }
        return path;
    }

    private static string FileAt(string dir, string name)
    {
        string path = CheckPath(Path.Combine(dir, name));
        Require(!Directory.Exists(path), "预期是文件，实际为目录：" + path);
        return path;
    }

    private static DirectoryInfo Game(string path)
    {
        Require(!String.IsNullOrWhiteSpace(path), "请选择游戏目录，或拖入 WoH.exe。");
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        if (String.Equals(Path.GetFileName(full), Main, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            full = Path.GetDirectoryName(full);
        DirectoryInfo dir = new DirectoryInfo(full);
        Require(dir.Exists && dir.Parent != null, "请选择游戏文件夹或 WoH.exe。");
        CheckPath(dir.FullName);
        foreach (string name in Archives) FileAt(dir.FullName, name);
        Require(File.Exists(FileAt(dir.FullName, Main)), "缺少 WoH.exe，请选择游戏目录。");
        FileAt(dir.FullName, "data00000.hfa");
        FileAt(dir.FullName, "data02900.hfa");
        return dir;
    }

    private static void CheckLauncher(Plan p)
    {
        string now = HashFile(FileAt(p.Game, Main));
        p.Before[Main] = now;
        if (now == p.SteamExe) return;
        Require(now != Steam11 && now != Steam12, "主程序与游戏数据版本不一致，请还原同一版本的文件。");
        if (p.DataOnly)
        {
            Require(!Launchers.Contains(now), "启动器已变更，请重新选择游戏目录。");
            p.Notes.Add("仅处理匹配的 1.1 数据，保留未识别的主程序和插件。");
            return;
        }
        if (now == WoH2 && p.SteamExe == Steam12)
        {
            p.Launcher = FileAt(p.Game,Main);
            p.Before[Main] = now;
            p.Labels.Add("WoH_CHS 2.0.0");
            return;
        }
        if (Launchers.Contains(now))
        {
            foreach (string name in new[] { "WoH.steam.exe", "WoH.original.exe" })
            {
                string saved = FileAt(p.Game, name);
                if (!File.Exists(saved) || HashFile(saved) != p.SteamExe) continue;
                p.Launcher = saved;
                p.Before[Main] = now;
                p.Labels.Add("澄空旧启动器");
                return;
            }
        }
        throw new InvalidDataException("未找到经核验的 Steam " + p.Build.version + " 同版主程序。" + SteamRepair);
    }

    private static void RestoreLauncher(Plan p, string dest)
    {
        // v2.0.0 发行物中含未改动的 Steam 1.2 文件。只从用户的已知版本中取出，前后均校验。
        if (p.Before[Main] == WoH2 && p.SteamExe == Steam12)
        {
            byte[] data = File.ReadAllBytes(p.Launcher);
            Require(HashBytes(data) == WoH2, "旧启动器已改变。");
            using (var f = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
            {
                f.Write(data, 482064, 5970504);
                f.Flush(true);
            }
        }
        else CopyArchive(p.Launcher,dest);
        Require(HashFile(dest)==p.SteamExe, "恢复的主程序未通过同版原件校验。");
    }

    private static void IdentifyExtras(Plan p)
    {
        foreach (var item in Extras)
        {
            if (item.Key == "steam_appid.txt") continue;
            string file = FileAt(p.Game, item.Key);
            if (!File.Exists(file)) continue;
            // 两代移植的同名 DLL 大小写不同。备份和恢复要沿用磁盘上的名字。
            var actual = new DirectoryInfo(Path.GetDirectoryName(file)).EnumerateFiles(Path.GetFileName(file))
                .Single(x => String.Equals(x.Name, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
            string key = Path.Combine(Path.GetDirectoryName(item.Key), actual.Name);
            string sha = HashFile(file);
            if (item.Value.Contains(sha))
            {
                p.Extra[key] = sha;
                p.Labels.Add(item.Key == Proxy || item.Key.StartsWith("Yozora") ? "Yozora" : "澄空移植");
            }
            else if (item.Key == Proxy || item.Key == "woh_data.dll")
                p.Unknown[key] = sha;
        }
        if (p.Launcher != null || p.Labels.Contains("澄空移植"))
        {
            string file = FileAt(p.Game, "steam_appid.txt");
            if (File.Exists(file) && new FileInfo(file).Length <= 32 && Extras["steam_appid.txt"].Contains(HashFile(file)))
                p.Extra["steam_appid.txt"] = Extras["steam_appid.txt"][0];
        }
    }
}
