using System;

namespace FlowsAsCode.AppCode
{
    /// <summary>Where the local file of a flow stands compared with the organization</summary>
    public enum LocalState
    {
        /// <summary>No file in the folder for this flow yet</summary>
        NotOnDisk,

        /// <summary>The file holds the same definition as the organization</summary>
        Same,

        /// <summary>The file was changed and not pushed</summary>
        Changed,

        /// <summary>The file was changed and isn't a valid flow definition</summary>
        Invalid
    }

    /// <summary>A cloud flow of the organization (workflow record with category 5) and its local file</summary>
    public class CloudFlow
    {
        /// <summary>
        /// workflowid. Solution flows keep it across environments, so the links file works on all of them
        /// </summary>
        public Guid Id { get; set; }

        public bool IsManaged { get; set; }

        /// <summary>
        /// True when the flow is turned on (statecode 1)
        /// </summary>
        public bool IsOn { get; set; }

        /// <summary>
        /// Text of the local file when it was last read, or null when there is none
        /// </summary>
        public string LocalContent { get; set; }

        /// <summary>Problems found in the local file, when it changed</summary>
        public FlowCheck LocalCheck { get; set; }

        /// <summary>
        /// Full path of the local file, existing or not
        /// </summary>
        public string LocalPath { get; set; }

        public DateTime? ModifiedOn { get; set; }

        public string Name { get; set; }

        /// <summary>
        /// True when the owner's user is disabled, for example someone who left: Power Automate
        /// then refuses to turn the flow on (MissingUserDetails)
        /// </summary>
        public bool OwnerDisabled { get; set; }

        public Guid? OwnerId { get; set; }

        public string OwnerName { get; set; }

        /// <summary>
        /// Text shown in the Owner column of the list
        /// </summary>
        public string OwnerText => OwnerDisabled ? $"{OwnerName} (disabled)" : OwnerName ?? string.Empty;

        /// <summary>
        /// clientdata as last read from or pushed to the organization. Used to see whether someone
        /// else changed the flow on the organization in the meantime
        /// </summary>
        public string OrganizationContent { get; set; }

        /// <summary>
        /// workflowidunique: the name of the flow in Power Automate, used to open it there
        /// </summary>
        public Guid? UniqueId { get; set; }

        public LocalState State
        {
            get
            {
                if (LocalContent == null) return LocalState.NotOnDisk;
                if (FlowJson.AreSame(LocalContent, OrganizationContent)) return LocalState.Same;
                return LocalCheck != null && !LocalCheck.IsValid ? LocalState.Invalid : LocalState.Changed;
            }
        }

        /// <summary>
        /// Text shown in the State column of the list
        /// </summary>
        public string StateText
        {
            get
            {
                switch (State)
                {
                    case LocalState.NotOnDisk: return "Not saved to the folder";
                    case LocalState.Same: return "Same as the organization";
                    case LocalState.Changed: return IsManaged ? "Changed, but managed (read-only)" : "Changed, not pushed";
                    default: return "Changed, has errors";
                }
            }
        }
    }
}
