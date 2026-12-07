using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using RealtimeGraphs;

public class InterfaceController : MonoBehaviour
{
    public static InterfaceController Instance { get; private set; }
    private void Awake()
    {
        if(OpenPopups == null)
        {
            OpenPopups = new HashSet<IPopup>();
        }

        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
    }


    public HashSet<IPopup> OpenPopups;

    private GraphInputManager[] inputManagers;

    [SerializeField] bool popupOpen = true;

    void Start()
    {
        inputManagers = FindObjectsByType<GraphInputManager>();

        RestrictControls();
    }

    void FixedUpdate()
    {
        if(OpenPopups.Count == 0 && popupOpen == true)
        {
            ActivateControls();
            popupOpen = false;
        }
        else if(OpenPopups.Count >= 1 && popupOpen == false)
        {
            RestrictControls();
            popupOpen = true;
        }
    }

    void RestrictControls()
    {
        foreach(GraphInputManager m in inputManagers)
        {
            m.disableGraphs = true;
        }
    }

    void ActivateControls()
    {
        foreach(GraphInputManager m in inputManagers)
        {
            m.disableGraphs = false;
        }
    }

    public void AddPopup(IPopup i)
    {
        if(OpenPopups == null)
        {
            OpenPopups = new HashSet<IPopup>();
        }
        OpenPopups.Add(i);
    }

    public bool RemovePopup(IPopup i)
    {
        return OpenPopups.Remove(i);
    }
}

public interface IPopup
{
    
}
