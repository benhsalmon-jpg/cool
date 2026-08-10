using UnityEngine;

[System.Serializable]
public class ChestItem
{
    public ItemSO item;
    public int amount;
}

public class StorageChest : MonoBehaviour, IInteractable
{
    public int chestSize = 15;
    public ChestItem[] storedItems;

    private Slot[] slots;
    private bool isOpen;

    private void Awake()
    {
        storedItems = new ChestItem[chestSize];

        for (int i = 0; i < chestSize; i++)
        {
            storedItems[i] = new ChestItem();
        }
    }

    private void Start()
    {
        if (Inventory.instance != null)
        {
            slots = Inventory.instance.chestUI.GetComponentsInChildren<Slot>(true);
        }
        else
        {
            Debug.LogError("Inventory instance not found!");
        }
    }

    public void Interact()
    {
        if (!isOpen)
        {
            OpenChest();
        }
        else
        {
            CloseChest();
        }
    }

    private void OpenChest()
    {
        isOpen = true;
        LoadChestItems();
        Inventory.instance.OpenChestUI(this);
        FreezePlayer(true);
    }

    private void CloseChest()
    {
        SaveChestItems();
        Inventory.instance.CloseChestUI();
        FreezePlayer(false);
        isOpen = false;
    }

    /// <summary>
    /// Called when Inventory closes the chest UI (Tab/Escape) so local open state stays in sync.
    /// </summary>
    public void ForceCloseFromInventory()
    {
        isOpen = false;
    }

    private void FreezePlayer(bool freeze)
    {
        if (Inventory.instance == null)
        {
            Debug.LogError("Inventory instance not found!");
            return;
        }

        // Call the existing FreezePlayer method from Inventory
        Inventory.instance.FreezePlayer(freeze);
    }

    public void LoadChestItems()
    {
        if (slots == null) return;

        // Clear all slots first
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i].ClearSlot();
        }

        // Load items from storage into UI slots
        for (int i = 0; i < storedItems.Length && i < slots.Length; i++)
        {
            if (storedItems[i] != null && storedItems[i].item != null && storedItems[i].amount > 0)
            {
                slots[i].SetItem(storedItems[i].item, storedItems[i].amount);
            }
        }
    }

    public void SaveChestItems()
    {
        if (slots == null) return;

        // Clear current storage
        for (int i = 0; i < storedItems.Length; i++)
        {
            storedItems[i].item = null;
            storedItems[i].amount = 0;
        }

        // Save items from UI slots back to storage
        for (int i = 0; i < slots.Length && i < storedItems.Length; i++)
        {
            if (slots[i].HasItem())
            {
                storedItems[i].item = slots[i].GetItem();
                storedItems[i].amount = slots[i].GetAmount();
            }
        }
    }
}
