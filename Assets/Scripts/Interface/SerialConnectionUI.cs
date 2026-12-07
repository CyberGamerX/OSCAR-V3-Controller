using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Simple port-selection window for OSCAR's existing SerialCommunication component.
// Attach to an always-active UI GameObject, NOT the panel that gets hidden.
public sealed class SerialConnectionUI : MonoBehaviour, IPopup
{
    [Header("Existing serial connection")]
    [SerializeField] private SerialCommunication communication;

    [Header("UI references")]
    [SerializeField] private GameObject connectionPanel;
    [SerializeField] private Transform portListContent;
    [SerializeField] private Button portButtonTemplate;
    [SerializeField] private Button connectButton;
    [SerializeField] private TMP_Text statusText;
    [SerializeField] private Button disconnectButton; // Optional; place outside connectionPanel.

    [Header("Settings")]
    [SerializeField, Min(0.25f)] private float refreshInterval = 1f;

    private readonly List<Button> portButtons = new List<Button>();
    private string[] displayedPorts = Array.Empty<string>();
    private string selectedPort;
    private string errorMessage;
    private bool connecting;
    private Coroutine refreshRoutine;

    private void Awake()
    {
        if (communication == null || connectionPanel == null || portListContent == null ||
            portButtonTemplate == null || connectButton == null || statusText == null)
        {
            Debug.LogError("[OSCAR] SerialConnectionUI: assign all required Inspector references.", this);
            enabled = false;
            return;
        }

        portButtonTemplate.gameObject.SetActive(false);
        connectButton.onClick.AddListener(ConnectSelected);
        if (disconnectButton != null) disconnectButton.onClick.AddListener(Disconnect);
    }

    private void OnEnable()
    {
        communication.OnConnected += UpdateUI;
        communication.OnDisconnected += HandleDisconnected;
        if (!communication.IsConnected) RefreshPorts();
        UpdateUI();
        refreshRoutine = StartCoroutine(PollPorts());
    }

    private void OnDisable()
    {
        if (communication == null) return;
        communication.OnConnected -= UpdateUI;
        communication.OnDisconnected -= HandleDisconnected;
        if (refreshRoutine != null) StopCoroutine(refreshRoutine);
        refreshRoutine = null;
    }

    private void OnDestroy()
    {
        if (connectButton != null) connectButton.onClick.RemoveListener(ConnectSelected);
        if (disconnectButton != null) disconnectButton.onClick.RemoveListener(Disconnect);
    }

    void Start()
    {
        InterfaceController.Instance.AddPopup(this);
    }

    private IEnumerator PollPorts()
    {
        while (true)
        {
            yield return new WaitForSecondsRealtime(refreshInterval);
            if (!connecting && !communication.IsConnected) RefreshPorts();
        }
    }

    private void RefreshPorts()
    {
        try
        {
            string[] found = SerialCommunication.GetPorts();
            Array.Sort(found, StringComparer.OrdinalIgnoreCase);

            bool changed = found.Length != displayedPorts.Length;
            if (!changed)
            {
                for (int i = 0; i < found.Length; i++)
                {
                    if (found[i] == displayedPorts[i]) continue;
                    changed = true;
                    break;
                }
            }
            if (!changed) return;

            foreach (Button button in portButtons) Destroy(button.gameObject);
            portButtons.Clear();
            displayedPorts = found;

            foreach (string port in displayedPorts)
            {
                Button button = Instantiate(portButtonTemplate, portListContent);
                button.gameObject.SetActive(true);
                string capturedPort = port;
                button.onClick.AddListener(() => SelectPort(capturedPort));
                portButtons.Add(button);
            }

            if (Array.IndexOf(displayedPorts, selectedPort) < 0) selectedPort = null;
            UpdateUI();
        }
        catch (Exception ex)
        {
            errorMessage = "Could not list serial ports: " + ex.Message;
            UpdateUI();
        }
    }

    private void SelectPort(string port)
    {
        if (connecting) return;
        selectedPort = port;
        errorMessage = null;
        UpdateUI();
    }

    private async void ConnectSelected()
    {
        if (connecting || communication.IsConnected || string.IsNullOrEmpty(selectedPort)) return;
        string port = selectedPort;
        connecting = true;
        errorMessage = null;
        UpdateUI();

        try { await communication.ConnectAsync(port); }
        catch (Exception ex)
        {
            if (this != null)
            {
                errorMessage = "Connection failed: " + ex.Message;
                Debug.LogWarning("[OSCAR] Failed to connect to " + port + ": " + ex);
            }
        }
        finally
        {
            if (this != null)
            {
                connecting = false;
                if (!communication.IsConnected) RefreshPorts();

                SerialCommunication.Response response = await communication.CallFunctionAsync("StopAcquisition");

                UpdateUI();
            }
        }
    }

    private void HandleDisconnected()
    {
        errorMessage = null;
        if (!connecting) RefreshPorts();
        UpdateUI();
    }

    public void Disconnect() { if (communication != null) communication.Disconnect(); }

    private void UpdateUI()
    {
        bool connected = communication.IsConnected;
        
        if(connected)
        {
            InterfaceController.Instance.RemovePopup(this);
            connectionPanel.SetActive(false);
        }
        else
        {
            InterfaceController.Instance.AddPopup(this);
            connectionPanel.SetActive(true);
        }
        


        if (disconnectButton != null) disconnectButton.gameObject.SetActive(connected);

        connectButton.interactable = !connecting && !connected && !string.IsNullOrEmpty(selectedPort);
        for (int i = 0; i < portButtons.Count; i++)
        {
            portButtons[i].interactable = !connecting;
            TMP_Text label = portButtons[i].GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.text = displayedPorts[i] + (displayedPorts[i] == selectedPort ? "  (selected)" : "");
        }

        if (connecting) statusText.text = "Connecting to " + selectedPort + "...";
        else if (!string.IsNullOrEmpty(errorMessage)) statusText.text = errorMessage;
        else if (displayedPorts.Length == 0) statusText.text = "No serial ports detected.";
        else if (string.IsNullOrEmpty(selectedPort)) statusText.text = "Select a serial port.";
        else statusText.text = "Selected: " + selectedPort;
    }
}
