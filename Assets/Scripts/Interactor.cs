using TMPro;
using UnityEngine;

public class Interactor : MonoBehaviour
{
    [Header("Detection")]
    public float interactRange = 3f;

    [Tooltip("Radius used when pressing F to pick up all nearby items.")]
    public float pickupAllRange = 5f;

    [Header("UI")]
    public GameObject interactUI;
    public TextMeshProUGUI promptText;

    private IInteractable currentInteractable;
    private Item currentItem;

    private void Start()
    {
        if (interactUI != null)
            interactUI.SetActive(false);

        HidePrompt();

        if (promptText == null)
        {
            GameObject pickupPromptObj = GameObject.FindWithTag("PickupPrompt");
            if (pickupPromptObj != null)
                promptText = pickupPromptObj.GetComponentInChildren<TextMeshProUGUI>(true);
        }
    }

    private void Update()
    {
        DetectTarget();
        HandleInput();
    }

    private void DetectTarget()
    {
        currentInteractable = null;
        currentItem = null;

        if (Camera.main == null)
        {
            ClearUI();
            return;
        }

        Ray ray = new Ray(Camera.main.transform.position, Camera.main.transform.forward);
        if (Physics.Raycast(ray, out RaycastHit hit, interactRange))
        {
            currentItem = hit.collider.GetComponentInParent<Item>();
            if (currentItem == null)
                currentItem = hit.collider.GetComponent<Item>();

            // Prefer world items for the "Pick up" prompt; otherwise show interactables (door/chest/etc).
            if (currentItem == null)
            {
                currentInteractable = hit.collider.GetComponentInParent<IInteractable>();
                if (currentInteractable == null)
                    currentInteractable = hit.collider.GetComponent<IInteractable>();
            }
        }

        UpdatePromptUI();
    }

    private void UpdatePromptUI()
    {
        if (currentItem != null && currentItem.item != null)
        {
            ShowPrompt("Pick up " + currentItem.item.itemName);
            return;
        }

        if (currentInteractable != null)
        {
            ShowPrompt("Open");
            return;
        }

        ClearUI();
    }

    private void HandleInput()
    {
        if (Input.GetKeyDown(KeyCode.E))
            HandlePrimaryAction();

        if (Input.GetKeyDown(KeyCode.F))
            PickupAllNearbyItems();
    }

    private void HandlePrimaryAction()
    {
        if (currentItem != null)
        {
            if (Inventory.instance != null)
                Inventory.instance.PickupWorldItem(currentItem);

            currentItem = null;
            ClearUI();
            return;
        }

        if (currentInteractable != null)
        {
            currentInteractable.Interact();
        }
    }

    private void PickupAllNearbyItems()
    {
        if (Inventory.instance == null || Camera.main == null)
            return;

        Vector3 center = transform.position;
        Inventory.instance.PickupNearbyItems(center, pickupAllRange);

        // Refresh look target in case the aimed item was picked up.
        DetectTarget();
    }

    private void ShowPrompt(string message)
    {
        if (interactUI != null)
            interactUI.SetActive(true);

        if (promptText != null)
        {
            promptText.text = message;
            promptText.enabled = true;
        }
    }

    private void HidePrompt()
    {
        if (promptText != null)
            promptText.enabled = false;
    }

    private void ClearUI()
    {
        if (interactUI != null)
            interactUI.SetActive(false);

        HidePrompt();
    }
}
