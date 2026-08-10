using UnityEngine;
using System.Collections.Generic;
using TMPro;
using UnityEngine.UI;

public class CraftingStation : MonoBehaviour, IInteractable
{
    [SerializeField] protected List<Recipe> stationRecipes = new List<Recipe>();
    [SerializeField] protected GameObject stationMenu;
    [SerializeField] protected string stationName = "Crafting Station";

    [SerializeField] protected Transform craftingGrid;
    [SerializeField] protected GameObject craftingButtonPrefab;
    [SerializeField] protected GameObject itemNeededUIPrefab;

    protected Inventory playerInventory;
    protected bool isOpen = false;

    protected virtual void Start()
    {
        playerInventory = Inventory.instance;
        if (playerInventory == null)
        {
            Debug.LogError("Inventory instance not found!");
        }

        if (stationMenu != null)
        {
            stationMenu.SetActive(false);
        }
    }

    public virtual void Interact()
    {
        if (!isOpen)
        {
            OpenStation();
        }
        else
        {
            CloseStation();
        }
    }

    protected virtual void OpenStation()
    {
        // Mirror StorageChest.OpenChest: open UI, then freeze via Inventory.FreezePlayer
        isOpen = true;

        if (stationMenu != null)
        {
            stationMenu.SetActive(true);
        }

        DisableOtherMenus();
        PopulateCraftingGrid();

        if (playerInventory != null)
        {
            playerInventory.OpenStationUI(this);
            FreezePlayer(true);
        }
    }

    protected virtual void CloseStation()
    {
        // Mirror StorageChest.CloseChest: close UI, then unfreeze via Inventory.FreezePlayer
        if (stationMenu != null)
        {
            stationMenu.SetActive(false);
        }

        if (playerInventory != null)
        {
            playerInventory.CloseStationUI(this);
            FreezePlayer(false);
        }

        isOpen = false;
    }

    /// <summary>
    /// Called by Inventory when the shared UI freeze path closes this station (e.g. Tab/Escape).
    /// </summary>
    public virtual void ForceCloseFromInventory()
    {
        isOpen = false;

        if (stationMenu != null)
        {
            stationMenu.SetActive(false);
        }
    }

    public bool IsOpen => isOpen;

    protected virtual void FreezePlayer(bool freeze)
    {
        if (playerInventory == null)
        {
            Debug.LogError("Inventory instance not found!");
            return;
        }

        // Same helper pattern as StorageChest
        playerInventory.FreezePlayer(freeze);
    }

    protected virtual void Update()
    {
        if (isOpen && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Tab)))
        {
            CloseStation();
        }
    }

    protected virtual void DisableOtherMenus()
    {
        if (playerInventory == null)
        {
            Debug.LogWarning("Player inventory not found!");
            return;
        }

        if (playerInventory.craftingMenu != null && playerInventory.craftingMenu.activeInHierarchy)
        {
            playerInventory.craftingMenu.SetActive(false);
            Debug.Log("Crafting menu disabled - Station menu opened");
        }

        if (playerInventory.armoryMenu != null && playerInventory.armoryMenu.activeInHierarchy)
        {
            playerInventory.armoryMenu.SetActive(false);
            Debug.Log("Armory menu disabled - Station menu opened");
        }

        if (playerInventory.craftingtableMenu != null && playerInventory.craftingtableMenu.activeInHierarchy)
        {
            playerInventory.craftingtableMenu.SetActive(false);
            Debug.Log("Crafting table menu disabled - Station menu opened");
        }
    }

    protected virtual void PopulateCraftingGrid()
    {
        if (craftingGrid == null)
            return;

        for (int i = craftingGrid.childCount - 1; i >= 0; i--)
        {
            Destroy(craftingGrid.GetChild(i).gameObject);
        }

        foreach (Recipe recipe in stationRecipes)
        {
            if (!CanCraft(recipe))
            {
                continue;
            }

            GameObject buttonObj = Instantiate(craftingButtonPrefab, craftingGrid);
            Image img = buttonObj.transform.GetChild(0).GetComponent<Image>();
            img.sprite = recipe.result.icon;

            Button button = buttonObj.GetComponent<Button>();
            button.interactable = true;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => Craft(recipe));

            foreach (Ingredient ingredient in recipe.ingredients)
            {
                GameObject neededItem = Instantiate(itemNeededUIPrefab, buttonObj.transform.GetChild(1));
                neededItem.GetComponent<Image>().sprite = ingredient.item.icon;
                neededItem.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = "x" + ingredient.amount.ToString();
            }
        }
    }

    protected virtual bool CanCraft(Recipe recipe)
    {
        foreach (Ingredient ingredient in recipe.ingredients)
        {
            int totalFound = 0;

            foreach (Slot slot in GetAllPlayerSlots())
            {
                if (slot.HasItem() && slot.GetItem() == ingredient.item)
                {
                    totalFound += slot.GetAmount();
                }
            }

            if (totalFound < ingredient.amount)
                return false;
        }

        return true;
    }

    protected virtual void Craft(Recipe recipe)
    {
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

        List<Slot> allSlots = new List<Slot>();

        if (playerInventory.inventorySlotParent != null)
        {
            allSlots.AddRange(playerInventory.inventorySlotParent.GetComponentsInChildren<Slot>());
        }

        if (playerInventory.hotbarObj != null)
        {
            allSlots.AddRange(playerInventory.hotbarObj.GetComponentsInChildren<Slot>());
        }

        return allSlots;
    }
}
