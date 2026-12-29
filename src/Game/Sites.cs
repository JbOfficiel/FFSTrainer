using static FFSTrainer.Game.Op;

namespace FFSTrainer.Game;

public enum Cheat { Money, Popularity, Stock, InstantCook, NoBurn, Patience, Xp, FreeShop, Syrup, Temperature, PerfectOrders, Clean, CleanOil }

public sealed class CheatState
{
    public HashSet<Cheat> On { get; init; } = [];
    public int XpFactor { get; init; } = 10;
    public bool this[Cheat cheat] => On.Contains(cheat);
}

/// <summary>Original bytecode of a function, plus access to the engine functions and properties it needs.</summary>
public sealed class SiteContext(byte[] script, ulong owner, UnrealWorld world, Func<string, ulong> lookup)
{
    public byte[] Script => script;
    public ulong Ptr(int offset) => BitConverter.ToUInt64(script, offset);
    public byte[] Bytes(int offset, int length) => script.AsSpan(offset, length).ToArray();
    public ulong Math(string name) => lookup("/Script/Engine.KismetMathLibrary." + name);
    public ulong Lookup(string fullName) => lookup(fullName);
    public ulong Field(string name) => world.Property(owner, name).Address;
    public ulong FieldOf(string type, string name) => world.Property(lookup(type), name).Address;
    public uint NameOf(string fullName) => world.Describe(lookup(fullName))!.Value.Name;
}

/// <summary>A range of one function's bytecode. Build returns null when the original code must run.</summary>
public sealed record Site(string Function, int Offset, int Length, Cheat[] Cheats,
    (int Offset, string Pattern)[] Expected, Func<SiteContext, CheatState, byte[]?> Build);

public static class Sites
{
    const string G = "/Game/Blueprints/Gameplay/";
    const string State = "/Game/Blueprints/GameMode/GameState/BP_BakeryGameState_Ingame";
    const string Customer = "/Game/Blueprints/Characters/Customer/BP_Customer";
    const string Cook = "/Game/Blueprints/Characters/Player/AI_Cook/BP_Player_AI_Cook";
    const string BurgerMaker = "/Game/Blueprints/Characters/Player/AI_BurgerMaker/BP_Player_AI_BurgerMaker";
    const string CookClass = Cook + ".BP_Player_AI_Cook_C";
    // value = FClamp(field + amount, 0, 1)
    const string Accumulate = "0F P 00 P 68 P 01 P 00 P 16 0F P 00 P 68 P 00 P 37 d:0 37 d:1 16 0F P 01 P 00 P";
    const string Clamp = "0F P 00 P 68 P 00 P 37 d:0 37 ";

    public static readonly Site[] All = [.. Create()];

    static Site Replace(Cheat cheat, string function, int offset, string pattern, int length, int at, byte[] value) =>
        new(function, offset, length, [cheat], [(offset, pattern)], (c, s) =>
        {
            if (!s[cheat]) return null;
            var code = c.Bytes(offset, length);
            value.CopyTo(code, at);
            return code;
        });

    static Site Skip(Cheat cheat, string function, int offset, string pattern, int length) =>
        new(function, offset, length, [cheat], [(offset, pattern)], (_, s) => s[cheat] ? Fill([], offset, length) : null);

    static IEnumerable<Site> Create()
    {
        // SetRestaurantMoney: FClamp(value, 0, 999999) becomes FClamp(value, 1000000, 1000000).
        yield return new(State + "|SetRestaurantMoney", 10, 55, [Cheat.Money], [(10, Clamp + "d:999999 16")],
            (c, s) => s[Cheat.Money] ? Cat(c.Bytes(10, 36), Double(1_000_000), Double(1_000_000), [EndParms]) : null);

        // SetRestaurantPopularity: FClamp(value, 0, 1) becomes FClamp(value, 1, 1).
        yield return Replace(Cheat.Popularity, State + "|SetRestaurantPopularity", 10, Clamp + "d:1 16", 55, 36, Double(1));

        foreach (var site in Stock()) yield return site;
        foreach (var site in MeatTray()) yield return site;
        foreach (var site in Cooking()) yield return site;

        // UpdatePatience: the clock keeps running but the new value is not stored.
        yield return Skip(Cheat.Patience, Customer + "|UpdatePatience", 213, "45 N 00 P 16", 23);
        yield return Skip(Cheat.Patience, G + "DriveThru/BP_DriveThruCar|UpdatePatience", 193, "0F P 01 P 00 P", 27);

        // AddRestaurantExp: RestaurantExp + Value becomes RestaurantExp + Value * factor.
        yield return new(State + "|AddRestaurantExp", 0, 69, [Cheat.Xp], [(0, "0F P 00 P 68 P 01 P 00 P 16 45 N 00 P 16")], (c, s) =>
            !s[Cheat.Xp] ? null : Fill(Cat(c.Bytes(46, 13),
                Op.Math(c.Ptr(19), c.Bytes(27, 9), Op.Math(c.Math("Multiply_IntInt"), c.Bytes(36, 9), Int(s.XpFactor))), [EndParms]), 0, 69));

        // PurchaseProductsInCart: the total stays at 0; the balance check is passed.
        yield return Skip(Cheat.FreeShop, State + "|PurchaseProductsInCart", 1147, "0F P 00 P 00 P", 27);
        yield return Skip(Cheat.FreeShop, State + "|PurchaseProductsInCart", 1299, "07 i:2235 00 P", 14);
        // Renovation: AddRestaurantMoney(price * -1) becomes AddRestaurantMoney(price * 0).
        yield return Replace(Cheat.FreeShop, "/Game/UI/Ingame/Computer/Application/Renovation/W_App_Renovation_ProductDetails|ExecuteUbergraph_W_App_Renovation_ProductDetails",
            3724, "0F P 00 P 68 P ? P 00 P 37 d:-1 16", 55, 45, Double(0));

        // ReduceSyrup: FClamp(value, 0, 1) becomes FClamp(value, 1, 1).
        yield return Replace(Cheat.Syrup, G + "DrinkMachine/BP_BiBRack|ReduceSyrup", 139, Clamp + "d:1 16", 55, 36, Double(1));

        // SetTemperature: the stored value becomes a constant.
        yield return Replace(Cheat.Temperature, G + "DrinkMachine/BP_SingleDrinkCup|ExecuteUbergraph_BP_SingleDrinkCup", 97, "0F P 01 P 00 P", 27, 18, Double(5));
        yield return Replace(Cheat.Temperature, G + "IceCreamMachine/BP_IcecreamCup|ExecuteUbergraph_BP_IcecreamCup", 73, "0F P 01 P 00 P", 27, 18, Double(-5));

        // Coffee and milk: 70 is both what the machine pours and the game's own maximum; orders ask for at least 60.
        const string coffee = G + "CoffeeMachine/";
        yield return Replace(Cheat.Temperature, coffee + "BP_SingleCoffeeCup|ExecuteUbergraph_BP_SingleCoffeeCup", 97, "0F P 01 P 00 P", 27, 18, Double(70));
        yield return Replace(Cheat.Temperature, coffee + "BP_SingleCoffeeCup|AddMilk", 1254, "0F P 00 P 68 P 00 P 37 d:25 37 d:70 16", 55, 36, Double(70));
        yield return Replace(Cheat.Temperature, coffee + "BP_CoffeeMachine|CoffeeFillingUpdate", 1107, "0F P 19 ? P U P 01 P 00 P", 49, 40, Double(70));
        yield return Replace(Cheat.Temperature, coffee + "BP_MilkFrothingJug|ExecuteUbergraph_BP_MilkFrothingJug", 108, "0F P 01 P 00 P", 27, 18, Double(70));
        yield return Replace(Cheat.Temperature, coffee + "BP_MilkFrothingJug|AddMilk", 591, "0F P 01 P 00 P", 27, 18, Double(70));

        // Fries in their box: 55 is the temperature the game gives them when served; orders ask for at least 45.
        yield return Replace(Cheat.Temperature, G + "FastFood/BP_FriesScoopBase|ExecuteUbergraph_BP_FriesScoopBase", 475, "0F P 01 P 00 P", 27, 18, Double(55));

        // ScoreTray: CalculatedScore = GetTrayMatchPercentage(...) becomes CalculatedScore = 1.
        yield return Replace(Cheat.PerfectOrders, Customer + "|ScoreTray", 260, "0F P 00 P 00 P", 27, 18, Double(1));

        // GetTrayMatchPercentage lowers the price of each product scored under 75 %. There is one
        // SelectFloat(full price, reduced price, good enough) per product type: the full price is used in both cases.
        foreach (var offset in new[] { 1404, 1885, 2366, 2847, 3328, 3809 })
            yield return new(G + "Order/BP_Order|GetTrayMatchPercentage", offset, 55, [Cheat.PerfectOrders],
                [(offset, "0F P 00 P 68 P 00 P 00 P 00 P 16")],
                (c, s) =>
                {
                    if (!s[Cheat.PerfectOrders]) return null;
                    // The pattern alone cannot tell the original from our own change.
                    if (c.Bytes(offset + 27, 9).AsSpan().SequenceEqual(c.Bytes(offset + 36, 9)))
                        throw new InvalidOperationException("code déjà modifié");
                    return Cat(c.Bytes(offset, 36), c.Bytes(offset + 27, 9), c.Bytes(offset + 45, 10));
                });

        // SetOrderFeedback: the first defect found is no longer remembered, so the customer has nothing to complain about.
        yield return Skip(Cheat.PerfectOrders, Customer + "|SetOrderFeedback", 45, "0F P 01 P 00 P", 27);

        // Fry turns clean oil into waste oil, in each of the two tanks. Instead, waste oil goes back to clean oil.
        foreach (var (waste, clean) in new[] { (1622, 1803), (2532, 2713) })
        {
            yield return new(G + "Restaurant/BP_GasFryer|Fry", waste, 128, [Cheat.CleanOil],
                [(waste, Accumulate), (clean, "0F P 00 P 68 P 01 P 00 P 16")], (c, s) =>
                {
                    if (!s[Cheat.CleanOil]) return null;
                    var cleanOil = c.Ptr(clean + 28);
                    var wasteOil = c.Ptr(waste + 102);
                    return Fill(Cat(
                        Assign(cleanOil, Instance(cleanOil), Op.Math(c.Math("Add_DoubleDouble"), Instance(cleanOil), Instance(wasteOil))),
                        Assign(wasteOil, Instance(wasteOil), Double(0))), waste, 128);
                });
            yield return Skip(Cheat.CleanOil, G + "Restaurant/BP_GasFryer|Fry", clean + 101, "0F P 01 P 00 P", 27);
        }

        foreach (var site in Clean()) yield return site;
    }

    static IEnumerable<Site> Stock()
    {
        const string stack = G + "Item/BP_ItemStack";
        // TakeItemFromStack computes the same transform twice. The second computation is dropped to make room for a test:
        // trays, pans and held ingredients keep their normal count, every other container is no longer decremented.
        yield return new(stack + "|TakeItemFromStack", 241, 254, [Cheat.Stock],
            [(241, "0F P 00 P ? N 16"), (390, "5F 00 P 68 P"), (429, "16"), (430, "0F P 00 P 68 P 01 P 1D i:1 16 45 N 00 P 16"), (495, "5F")],
            (c, s) =>
            {
                if (!s[Cheat.Stock]) return null;
                var notEqual = c.Math("NotEqual_ClassClass");
                var itemClass = Instance(c.Field("ItemStackClass"));
                var decrement = Cat(c.Bytes(472, 13), c.Bytes(448, 24), [EndParms]);
                byte[][] classes = [.. new[]
                {
                    G + "FastFood/BP_SlimTray.BP_SlimTray_C",
                    G + "FastFood/BP_BurgerIngredientPan.BP_BurgerIngredientPan_C",
                    G + "FastFood/BP_BurgerPattyPan.BP_BurgerPattyPan_C",
                }.Select(n => Op.Math(notEqual, itemClass, Op.Object(c.Lookup(n))))];
                var held = Op.Math(notEqual, Op.Math(c.Lookup("/Script/Engine.GameplayStatics.GetObjectClass"), [Self]),
                    Op.Object(c.Lookup(G + "FastFood/Burger/BP_MultipleIngredient.BP_MultipleIngredient_C")));
                byte[][] tests = [.. classes, held];
                var start = 241 + 40 + tests.Sum(t => t.Length + 5) + 5;
                var code = Cat(c.Bytes(390, 40), Cat([.. tests.Select(t => GoToIfNot(start, t))]), GoTo(495), decrement);
                return Fill(code, 241, 254);
            });

        // Direct "count - 1" on a pan, or on a box of packets: the constant 1 becomes 0.
        foreach (var (function, offset) in new[]
        {
            (G + "Restaurant/BP_GasGriddle|CookingAreaInteractionStartedInternal", 1179),
            (G + "FastFood/BP_FryerBasket|FryerBasketInteractionStarted", 1783),
            (G + "FastFood/Burger/BP_BeefPatty|BeefPattyInteractionStarted", 1842),
            (G + "FastFood/Burger/BP_BurgerWrapper|BurgerWrapperPressedEvent", 5636),
            (stack + "|AddItemToStack", 2086),
        })
            yield return Replace(Cheat.Stock, function, offset, "0F P 00 P 68 P 19 ? P U P 01 P 1D i:1 16", 64, 58, Int(0));

        yield return Replace(Cheat.Stock, G + "FastFood/BP_SauceBottle|GetSauceSquirt", 58, "0F P 00 P 68 P 01 P 1D i:1 16", 42, 36, Int(0));

        // Fried food leaves the basket, or the fries warmer, through three paths. The amount taken is delivered but the
        // source keeps its count: fries and nuggets, patties put on a tray one by one, then all at once.
        // The hired cook (game 0.7.0) only ends a batch once its basket is empty, so what it takes is still counted.
        const string setCount = "19 00 P U P ? N 00 P 16";
        yield return new("/Game/Blueprints/BPL_Bakery|UpdateFryingDataAndStackCount", 1145, 226, [Cheat.Stock],
            [(1145, "0F P 00 P 68 P 00 P 19 00 P U P 01 P 16 " + setCount + " 0F P 00 P 68 P 19 00 P U P 01 P 00 P 16 " + setCount)], (c, s) =>
            {
                if (!s[Cheat.Stock]) return null;
                // Target.SetItemStackCount(sum), without the intermediate variable, to make room for the test.
                byte[] SetCount(int call, int sum)
                {
                    var body = Cat(c.Bytes(call + 22, 13), c.Bytes(sum + 18, 50), [EndParms]);
                    return Cat(c.Bytes(call, 10), BitConverter.GetBytes(body.Length), c.Bytes(call + 14, 8), body);
                }
                var holder = c.FieldOf(G + "Item/BP_Item.BP_Item_C", "PlayerHolding");
                var heldByCook = Is(InContext(c.Bytes(1213 + 1, 9), holder, Instance(holder)), c.Lookup(CookClass));
                return Fill(Cat(SetCount(1213, 1145), GoToIfNot(1145 + 226, heldByCook), SetCount(1326, 1258)), 1145, 226);
            });
        yield return new(G + "FastFood/BP_FryerBasket|FryerBasketInteractionStarted", 3319, 65, [Cheat.Stock],
            [(3319, "0F P 00 P 68 P 01 P 1D i:1 16 45 N 00 P 16"), (3430, "19 00 P")], (c, s) =>
                !s[Cheat.Stock] ? null : Fill(Cat(
                    GoToIfNot(3319 + 65, Is(c.Bytes(3431, 9), c.Lookup(CookClass))),
                    c.Bytes(3361, 13), c.Bytes(3319 + 18, 24), [EndParms]), 3319, 65));
        // The cook waits, basket in hand, for room in the fries warmer; a warmer that never empties would block it for good.
        // What does not fit is dropped instead.
        const int emptied = 1100, full = 1586;
        yield return new(Cook + "|DoFryWarmer", full, 119, [Cheat.Stock],
            [(emptied, "14 00 P 68 P 01 P 01 P 16"), (1338, "? N 00 P 00 P 16"), (full, "0F P 01 P 1D i:25")], (c, s) =>
                !s[Cheat.Stock] ? null : Fill(Cat(
                    InContext(c.Bytes(1338 + 13, 9), 0, Call(c.NameOf(stack + ".BP_ItemStack_C.SetItemStackCount"), Int(0))),
                    GoTo(emptied)), full, 119));
        // The cook puts patties from a pan on the griddle.
        yield return Skip(Cheat.Stock, Cook + "|DoPlacePatties", 1574, "19 ? P U P ? N 00 P 16", 45);
        // The burger maker (game 0.8.0) takes slices from a pan. When it returns a supply to a stack, the stack is still
        // full: the count is clamped by the game, so the "is it full" test is skipped.
        yield return Skip(Cheat.Stock, BurgerMaker + "|TakeSlices", 793, "19 ? P U P ? N 00 P 16", 45);
        yield return new(BurgerMaker + "|GiveBack", 418, 76, [Cheat.Stock], [(464, "07 i:494 00 P")],
            (_, s) => s[Cheat.Stock] ? Fill([], 418, 76) : null);
        yield return Skip(Cheat.Stock, G + "FastFood/BP_SlimTray|SlimTrayInteractionStarted", 1614, setCount, 45);

        // The remaining amount is computed but no longer stored.
        const string stored = "0F P 19 ? P U P 01 P 00 P";
        yield return Skip(Cheat.Stock, G + "FastFood/BP_SauceBottle|SauceBottleInteractionStarted", 1059, stored, 49);
        yield return Skip(Cheat.Stock, G + "FastFood/BP_SauceCan|SauceCanInteractionStarted", 971, "0F P 01 P 00 P", 27);
        yield return Skip(Cheat.Stock, G + "CoffeeMachine/BP_CoffeeMachine|RemoveCoffeeFromContainer", 111, "0F P 01 P 00 P", 27);
        yield return Skip(Cheat.Stock, G + "CoffeeMachine/BP_MilkFrothingJug|AddMilk", 873, stored, 49);
        yield return Skip(Cheat.Stock, G + "CoffeeMachine/BP_SingleCoffeeCup|AddMilk", 1465, stored, 49);
        yield return Skip(Cheat.Stock, G + "Restaurant/BP_GasFryer|FillEmptyOil", 1698, stored, 49);
    }

    /// <summary>
    /// A meat tray holds real patties, not a count. When a burger takes one, an identical patty is put back on the tray.
    /// The code lives in a function the game never calls (its name says it does not work): the burger wrapper calls it
    /// instead of "remove from the tray, then attach to the burger".
    /// </summary>
    static IEnumerable<Site> MeatTray()
    {
        const string dead = G + "Restaurant/BP_FriesWarmer|OLDCalismiyorScoopItemAreaInteractionStarted";
        const string wrapper = G + "FastFood/Burger/BP_BurgerWrapper";
        const string slimTray = G + "FastFood/BP_SlimTray.BP_SlimTray_C";
        const string item = G + "Item/BP_Item.BP_Item_C";
        const string patty = G + "FastFood/Burger/BP_PattyBase.BP_PattyBase_C";
        const string beef = G + "FastFood/Burger/BP_BeefPatty.BP_BeefPatty_C";

        yield return new(wrapper + "|BurgerWrapperPressedEvent", 7487, 110, [Cheat.Stock],
            [(7487, "19 19 00 P U P 01 P U P 45 N 00 P 27 00 P 16 45 N 00 P 00 P 27 16")],
            (c, s) => !s[Cheat.Stock] ? null : Fill(
                CallNative(c.Lookup(dead), [True], c.Bytes(7487 + 99, 9), c.Bytes(7487 + 90, 9), c.Bytes(7487 + 2, 9)), 7487, 110));

        // The burger maker holds the patty before putting it on the burger: only the tray part is used, hence the flag.
        yield return new(BurgerMaker + "|BuildPatty", 1506, 55, [Cheat.Stock],
            [(1336, "? N 01 P 01 P 16"), (1506, "19 00 P U P ? N 00 P 27 00 P 16"), (1561, "5F 01 P 00 P")],
            (c, s) => !s[Cheat.Stock] ? null : Fill(
                CallNative(c.Lookup(dead), [False], [Self], c.Bytes(1561 + 10, 9), c.Bytes(1336 + 13, 9)), 1506, 55));

        const int length = 1200;
        yield return new(dead, 0, length, [Cheat.Stock],
            [(0, "4C i:1553 0F P 00 P 1D i:0 0F P 00 P 2E P 00 P"), (1552, "4D 04 0B 53")],
            (c, s) =>
            {
                if (!s[Cheat.Stock]) return null;
                byte[] Var(string name) => Local(c.FieldOf(dead, name));
                // Parameters: whether to attach the patty to the burger, the player, the patty taken, the tray.
                var attachIt = Var("bAuthority");
                var player = Var("Interactor");
                var taken = Var("Interacted");
                var tray = Var("InputAction");
                var copy = Var("TestItem");
                var flag = Var("CallFunc_IsValid_ReturnValue");
                var place = Var("CallFunc_MakeTransform_ReturnValue");
                var transform = c.FieldOf(dead, "CallFunc_MakeTransform_ReturnValue");
                byte[] Of(byte[] target, string type, string field)
                {
                    var property = c.FieldOf(type, field);
                    return InContext(target, property, Instance(property));
                }
                byte[] CopyField(string type, string field) =>
                    Assign(c.FieldOf(type, field), Of(copy, type, field), Of(taken, type, field));
                byte[] CopyFlag(string type, string field) => Cat([LetBool], Of(copy, type, field), Of(taken, type, field));
                byte[] Do(byte[] target, string type, string function, params byte[][] args) =>
                    InContext(target, 0, Call(c.NameOf(type + "." + function), args));
                var classOf = Op.Math(c.Lookup("/Script/Engine.GameplayStatics.GetObjectClass"), taken);
                var area = Of(tray, slimTray, "TrayItemArea");
                byte[] end = [Return, Nothing];

                var remove = InContext(area, 0, Call(c.NameOf(G + "Item/BP_ItemArea.BP_ItemArea_C.RemoveItem"), taken, [True], flag));
                var attach = Call(c.NameOf(wrapper + ".BP_BurgerWrapper_C.AttachIngredient"), taken, player, [True]);
                var taking = Cat(
                    remove, GoToIfNot(remove.Length + 5 + attachIt.Length + attach.Length, attachIt), attach,
                    Assign(transform, place, InContext(taken, transform, CallNative(c.Lookup("/Script/Engine.Actor.GetTransform")))),
                    [LetObj], copy, Op.Math(c.Lookup("/Script/Engine.GameplayStatics.BeginDeferredActorSpawnFromClass"),
                        [Self], classOf, place, Op.Byte(1), [NoObject], Op.Byte(1)),
                    [LetObj], copy, Op.Math(c.Lookup("/Script/Engine.GameplayStatics.FinishSpawningActor"), copy, place, Op.Byte(1)));
                var common = Cat(CopyField(patty, "Doneness"), CopyField(patty, "FryingTags"), Do(copy, patty, "OnRep_Doneness"));
                var beefOnly = Cat(
                    CopyField(beef, "MeatTopDoneness"), CopyField(beef, "MeatBottomDoneness"), CopyField(beef, "CheeseMeltingValue"),
                    CopyFlag(beef, "bHasCheese"), CopyFlag(beef, "bFlipped"),
                    Do(copy, beef, "UpdatePattyFlipped"), Do(copy, beef, "UpdateFlippingMaterial"), Do(copy, beef, "UpdateCheese"));
                var isBeef = Op.Math(c.Math("EqualEqual_ClassClass"), classOf, Op.Object(c.Lookup(beef)));
                var store = Do(tray, slimTray, "TryAddPatty", copy, [NoObject], flag);
                var discard = Do(copy, item, "SafeDestroyItem");
                var valid = Op.Math(c.Lookup("/Script/Engine.KismetSystemLibrary.IsValid"), copy);

                var afterCheck = taking.Length + 5 + valid.Length;
                var storeAt = afterCheck + common.Length + 5 + isBeef.Length + beefOnly.Length;
                var discardAt = storeAt + store.Length + 5 + flag.Length + end.Length;
                var endAt = discardAt + discard.Length;
                var code = Cat(taking, GoToIfNot(endAt, valid), common, GoToIfNot(storeAt, isBeef), beefOnly,
                    store, GoToIfNot(discardAt, flag), end, discard, end);
                return Cat(code, Enumerable.Repeat(Nothing, length - code.Length).ToArray());
            });
    }

    static IEnumerable<Site> Cooking()
    {
        const string beef = G + "FastFood/Burger/BP_BeefPatty|CookBeefPatty";
        foreach (var offset in new[] { 257, 1240 })
            yield return new(beef, offset, 128, [Cheat.InstantCook, Cheat.NoBurn], [(offset, Accumulate)], (c, s) =>
            {
                if (!s[Cheat.InstantCook] && !s[Cheat.NoBurn]) return null;
                var meat = c.Ptr(offset + 102);
                var current = Instance(meat);
                var cooked = c.Bytes(offset + 18, 28);
                var max = c.Math("FMax");
                var value = (s[Cheat.InstantCook], s[Cheat.NoBurn]) switch
                {
                    (true, true) => Op.Math(max, current, Double(0.5)),
                    (true, false) => Op.Math(max, cooked, Double(0.5)),
                    _ => Op.Math(max, Op.Math(c.Math("FMin"), cooked, Double(0.5)), current),
                };
                return Fill(Assign(meat, current, value), offset, 128);
            });

        const string fry = "0F P 00 P 68 P 01 P 00 P 16 " + "0F P 00 P 38 ? ? P " + "0F P 00 P 68 P 00 P 00 P 16 " +
            "0F P 00 P 68 P 19 00 P U P 01 P 00 P 16 " + "19 51 00 P U P ? N 00 P 16";
        yield return new(G + "Restaurant/BP_GasFryer|Fry", 973, 235, [Cheat.InstantCook, Cheat.NoBurn], [(973, fry)], (c, s) =>
        {
            if (!s[Cheat.InstantCook] && !s[Cheat.NoBurn]) return null;
            const int cast = 1019, product = 1048, sum = 1094, call = 1162;
            var doneness = c.Bytes(sum + 27, 31);
            var speed = c.Bytes(973 + 18, 28);
            var max = c.Math("FMax");
            if (s[Cheat.InstantCook] && s[Cheat.NoBurn])
                return Cat(c.Bytes(973, sum - 973), c.Bytes(sum, 18), Op.Math(max, doneness, Double(0.5)), c.Bytes(call, 46));
            var step = Op.Math(c.Ptr(product + 19), c.Bytes(product + 27, 9), speed);
            var added = Op.Math(c.Ptr(sum + 19), doneness, step);
            var result = s[Cheat.InstantCook] ? Op.Math(max, added, Double(0.5)) : added;
            // Same call, with the expression in place of the local variable.
            var body = Cat(c.Bytes(call + 23, 13), result, [EndParms]);
            var set = Cat(c.Bytes(call, 11), BitConverter.GetBytes(body.Length), c.Bytes(call + 15, 8), body);
            var code = Cat(c.Bytes(cast, 29), set);
            if (!s[Cheat.InstantCook])
                code = Cat(GoToIfNot(973 + 235, Op.Math(c.Math("Less_DoubleDouble"), doneness, Double(0.5))), code);
            return Fill(code, 973, 235);
        });
    }

    static IEnumerable<Site> Clean()
    {
        // Bins: the stored level becomes 0.
        yield return new(G + "Trash/BP_GarbageContainer_AC|SetFillPercentage", 0, 27, [Cheat.Clean], [(0, "0F P 01 P 00 P")],
            (c, s) => s[Cheat.Clean] ? Cat(c.Bytes(0, 18), Int(0), [Nothing, Nothing, Nothing, Nothing]) : null);

        // ReleaseTrays runs when customers free a table. Each tray is destroyed instead of being left for the player, after
        // everything placed on it: destroying a tray does not destroy its contents.
        const string itemClass = G + "Item/BP_Item.BP_Item_C";
        yield return new(G + "CustomerTables/BP_Customer_TableBase|ReleaseTrays", 368, 506, [Cheat.Clean],
            [(5, "0F P 00 P 1D i:0"), (207, "4C i:874"), (401, "14 00 P 68 P 19 00 P U P 01 P 16"), (452, "4F"),
             (508, "0F P 00 P 19 20 P U P 1C P 19 19 00 P U P 01 P U P 01 P 16"),
             (691, "19 20 P U P 1C P 19 19 00 P U P 01 P U P 01 P 00 P 00 P 16"),
             (874, "0F P 00 P 68 P 00 P 1D i:1 16")],
            (c, s) =>
            {
                if (!s[Cheat.Clean]) return null;
                const int count = 508, get = 691, start = 368;
                var counter = c.Ptr(6);
                var tray = c.Bytes(get + 33, 9);
                var index = c.Ptr(get + 85);
                var item = c.Bytes(get + 93, 9);
                var area = c.FieldOf(itemClass, "ItemArea");
                var valid = Op.Math(c.Lookup("/Script/Engine.KismetSystemLibrary.IsValid"), InContext(tray, area, Instance(area)));
                var destroy = Call(c.NameOf(itemClass + ".SafeDestroyItem"));
                var subtract = c.Math("Subtract_IntInt");
                byte[] Decrease(ulong variable, byte[] from) => Assign(variable, Local(variable), Op.Math(subtract, from, Int(1)));

                var head = Cat([PopFlowIfNot], valid, c.Bytes(count, 103), Decrease(index, c.Bytes(count + 9, 9)));
                var loop = start + head.Length;
                var test = Op.Math(c.Math("GreaterEqual_IntInt"), Local(index), Int(0));
                var body = Cat(c.Bytes(get, 103), InContext(item, 0, destroy), Decrease(index, Local(index)), GoTo(loop));
                var after = loop + 5 + test.Length + body.Length;
                return Fill(Cat(head, GoToIfNot(after, test), body,
                    InContext(tray, 0, destroy), Decrease(counter, Local(counter)), [PopFlow]), start, 506);
            });
    }
}
