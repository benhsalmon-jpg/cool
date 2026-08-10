using UnityEngine;
using System.Collections.Generic;
using TMPro;
using UnityEngine.UI;

/// <summary>
/// World crafting workbench. Mirrors StorageChest: Inventory owns the shared UI /
/// freeze path via OpenStationUI / CloseStationUI; this script populates recipes
/// and consumes / grants items through the player inventory slots.
/// </summary>
public class CraftingStation : MonoBehaviour, IInteractable
{
    [SerializeField] protected List<Recipe> stationRecipes = new List<Recipe>();
    [Tooltip("Optional override. When empty, uses Inventory.craftingtableMenu.")]
    [SerializeField] protected GameObject stationMenu;
    [SerializeField] protected string stationName = "Crafting Station";

    [Tooltip("Optional override. When empty, uses the Grid under the station menu.")]
    [SerializeField] protected Transform craftingGrid;
    [SerializeField] protected GameObject craftingButtonPrefab;
    [SerializeField] protected GameObject itemNeededUIPrefab;

    protected Inventory playerInventory;
    protected bool isOpen = false;

    /// <summary>
    /// Menu Inventory should show/hide for this station (custom override or shared craftingtableMenu).
    /// </summary>
    public GameObject ResolvedStationMenu
    {
        get
        {
            if (stationMenu != null)
                return stationMenu;

            if (playerInventory != null)
                return playerInventory.craftingtableMenu;

            return null;
        }
    }

    public bool IsOpen => isOpen;

    protected virtual void Start()
    {
        playerInventory = Inventory.instance;
        if (playerInventory == null)
        {
            Debug.LogError("Inventory instance not found!");
            return;
        }

        ResolveBindings();
    }

    public virtual void Interact()
    {
        if (!isOpen)
            OpenStation();
        else
            CloseStation();
    }

    protected virtual void OpenStation()
    {
        if (playerInventory == null)
            playerInventory = Inventory.instance;

        if (playerInventory == null)
        {
            Debug.LogError("Inventory instance not found!");
            return;
        }

        ResolveBindings();

        isOpen = true;

        // Same order as StorageChest.OpenChest: hand UI to Inventory, then freeze.
        playerInventory.OpenStationUI(this);
        PopulateCraftingGrid();
        FreezePlayer(true);
    }

    protected virtual void CloseStation()
    {
        if (playerInventory != null)
        {
            playerInventory.CloseStationUI(this);
            FreezePlayer(false);
        }

        isOpen = false;
    }

    /// <summary>
    /// Called by Inventory when the shared UI freeze path closes this station (e.g. Tab/Escape).
    /// Inventory is responsible for hiding the menu, matching StorageChest.
    /// </summary>
    public virtual void ForceCloseFromInventory()
    {
        isOpen = false;
    }

    protected virtual void FreezePlayer(bool freeze)
    {
        if (playerInventory == null)
        {
            Debug.LogError("Inventory instance not found!");
            return;
        }

        playerInventory.FreezePlayer(freeze);
    }

    protected virtual void ResolveBindings()
    {
        if (playerInventory == null)
            return;

        if (stationMenu == null)
            stationMenu = playerInventory.craftingtableMenu;

        if (craftingGrid == null && stationMenu != null)
        {
            Transform grid = stationMenu.transform.Find("Grid");
            if (grid == null)
            {
                foreach (Transform child in stationMenu.GetComponentsInChildren<Transform>(true))
                {
                    if (child != stationMenu.transform && child.name == "Grid")
                    {
                        grid = child;
                        break;
                    }
                }
            }

            craftingGrid = grid;
        }

        if (craftingButtonPrefab == null)
            craftingButtonPrefab = playerInventory.craftingButtonprefab;

        if (itemNeededUIPrefab == null)
            itemNeededUIPrefab = playerInventory.itemNeededUIPrefab;
    }

    protected virtual IEnumerable<Recipe> GetRecipes()
    {
        if (stationRecipes != null && stationRecipes.Count > 0)
            return stationRecipes;

        if (playerInventory != null && playerInventory.allRecipes != null)
            return playerInventory.allRecipes;

        return System.Array.Empty<Recipe>();
    }

    protected virtual void PopulateCraftingGrid()
    {
        ResolveBindings();

        if (craftingGrid == null || craftingButtonPrefab == null || itemNeededUIPrefab == null)
        {
            Debug.LogWarning(stationName + ": crafting UI refs missing (grid/button/ingredient prefab).");
            return;
        }

        for (int i = craftingGrid.childCount - 1; i >= 0; i--)
        {
            Destroy(craftingGrid.GetChild(i).gameObject);
        }

        foreach (Recipe recipe in GetRecipes())
        {
            if (recipe == null || recipe.result == null)
                continue;

            if (!CanCraft(recipe))
                continue;

            GameObject buttonObj = Instantiate(craftingButtonPrefab, craftingGrid);
            Image img = buttonObj.transform.GetChild(0).GetComponent<Image>();
            img.sprite = recipe.result.icon;

            Button button = buttonObj.GetComponent<Button>();
            button.interactable = true;
            button.onClick.RemoveAllListeners();

            Recipe captured = recipe;
            button.onClick.AddListener(() => Craft(captured));

            if (recipe.ingredients == null)
                continue;

            foreach (Ingredient ingredient in recipe.ingredients)
            {
                if (ingredient == null || ingredient.item == null)
                    continue;

                GameObject neededItem = Instantiate(itemNeededUIPrefab, buttonObj.transform.GetChild(1));
                neededItem.GetComponent<Image>().sprite = ingredient.item.icon;
                neededItem.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = "x" + ingredient.amount.ToString();
            }
        }
    }

    protected virtual bool CanCraft(Recipe recipe)
    {
        if (recipe == null || recipe.ingredients == null)
            return false;

        // Prefer Inventory.CanCraft so station and inventory bag stay in sync.
        if (playerInventory != null)
            return playerInventory.CanCraft(recipe);

        return false;
    }

    protected virtual void Craft(Recipe recipe)
    {
        if (playerInventory == null)
            return;

        if (!CanCraft(recipe))
        {
            Debug.Log("Cannot craft recipe: insufficient ingredients");
            return;
        }

        ConsumeIngredients(recipe);
        playerInventory.AddItem(recipe.result, recipe.resultAmount);
        PopulateCraftingGrid();

        Debug.Log("Crafted at " + stationName + ": " + recipe.result.itemName);
    }

    protected virtual void ConsumeIngredients(Recipe recipe)
    {
        foreach (Ingredient ingredient in recipe.ingredients)
        {
            if (ingredient == null || ingredient.item == null)
                continue;

            int remaining = ingredient.amount;

            foreach (Slot slot in GetAllPlayerSlots())
            {
                if (!slot.HasItem()) continue;
                if (slot.GetItem() != ingredient.item) continue;

                int take = Mathf.Min(slot.GetAmount(), remaining);
                slot.SetItem(slot.GetItem(), slot.GetAmount() - take);

                if (slot.GetAmount() <= 0)
                    slot.ClearSlot();

                remaining -= take;

                if (remaining <= 0)
                    break;
            }
        }
    }

    protected List<Slot> GetAllPlayerSlots()
    {
        if (playerInventory == null)
        {
            Debug.LogWarning("Player inventory not found!");
            return new List<Slot>();
        }

        return playerInventory.GetPlayerSlots();
    }
}
